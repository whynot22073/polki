using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Threading;

namespace Polki
{
    // ---------- Отмена последних действий с полками (сами файлы не затрагивает) ----------
    // Запоминаем полки до и после действия и при отмене возвращаем только то, что действие изменило:
    // новые файлы и настройки, появившиеся позже, остаются.
    class UndoLog
    {
        public class State
        {
            public List<Zone> Zones = new List<Zone>();
            public List<string> Ignored = new List<string>();
            public List<Rule> Rules = new List<Rule>();
            public int Page, Pages;
        }
        class Step { public string Name, Screens; public State Was, Now; }

        const int Most = 30;
        static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;
        static readonly FieldInfo[] Fields = typeof(Zone).GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.Name != "Items" && f.Name != "Id").ToArray();
        static readonly string[] Bounds = { "X", "Y", "W", "H" }, Frame = { "Host", "Active", "Page", "AllPages", "Bare", "Desk" };

        readonly App app;
        readonly List<Step> steps = new List<Step>();
        Step open;

        public UndoLog(App app) { this.app = app; }

        public string Next { get { Close(); return steps.Count == 0 ? null : steps[steps.Count - 1].Name; } }
        public void Clear() { steps.Clear(); open = null; }

        State Copy()
        {
            Config c = app.Cfg;
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return js.Deserialize<State>(js.Serialize(new State { Zones = c.Zones, Ignored = c.Ignored, Rules = c.Rules, Page = c.Page, Pages = c.Pages }));
        }

        // Вызывается перед изменением. Всё, что произойдёт до конца этого действия, отменится разом
        public void Begin(string name, string screens)
        {
            if (open != null) return;
            open = new Step { Name = name, Screens = screens, Was = Copy() };
            app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Close));
        }

        void Close()
        {
            if (open == null) return;
            Step s = open; open = null;
            s.Now = Copy();
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            if (js.Serialize(s.Was) == js.Serialize(s.Now)) return; // ничего не изменилось
            steps.Add(s);
            if (steps.Count > Most) steps.RemoveAt(0);
        }

        // Файл переименовали: старые записи должны указывать на новое имя
        public void Renamed(string from, string to)
        {
            foreach (Step s in steps.Concat(open == null ? new Step[0] : new[] { open }))
                foreach (State t in new[] { s.Was, s.Now })
                {
                    if (t == null) continue;
                    foreach (List<string> l in t.Zones.Select(z => z.Items).Concat(new[] { t.Ignored }))
                        for (int i = 0; i < l.Count; i++) if (Eq.Equals(l[i], from)) l[i] = to;
                }
        }

        // Возвращает название отменённого действия; rebuild — менялся состав окон, changed — какие полки перерисовать
        public string Back(string screens, out bool rebuild, HashSet<string> changed)
        {
            Close(); rebuild = false;
            if (steps.Count == 0) return null;
            Step s = steps[steps.Count - 1]; steps.RemoveAt(steps.Count - 1);
            Config c = app.Cfg;
            for (int i = 0; i < s.Was.Zones.Count; i++)
            {
                Zone was = s.Was.Zones[i], now = s.Now.Zones.FirstOrDefault(z => z.Id == was.Id), cur = c.Zones.FirstOrDefault(z => z.Id == was.Id);
                if (now == null) // действие удалило полку
                {
                    if (cur == null) { c.Zones.Insert(Math.Min(i, c.Zones.Count), was); rebuild = true; }
                    continue;
                }
                if (cur == null) continue;
                foreach (FieldInfo f in Fields)
                {
                    if (Text(f.GetValue(was)) == Text(f.GetValue(now))) continue;
                    if (Bounds.Contains(f.Name) && s.Screens != screens) continue; // места от другого набора мониторов не годятся
                    f.SetValue(cur, f.GetValue(was)); changed.Add(cur.Id);
                    if (Frame.Contains(f.Name)) rebuild = true;
                }
                List<string> items = Merge(cur.Items, was.Items, now.Items);
                if (!items.SequenceEqual(cur.Items, Eq)) { cur.Items = items; changed.Add(cur.Id); }
            }
            foreach (Zone z in s.Now.Zones) // действие создало полку
                if (!s.Was.Zones.Any(q => q.Id == z.Id) && c.Zones.RemoveAll(q => q.Id == z.Id) > 0) rebuild = true;
            foreach (Zone z in c.Zones) if (z.Host != null && !c.Zones.Any(q => q.Id == z.Host)) { z.Host = null; rebuild = true; }
            c.Ignored = Merge(c.Ignored, s.Was.Ignored, s.Now.Ignored);
            foreach (Rule r in s.Was.Rules) if (!Has(s.Now.Rules, r) && !Has(c.Rules, r)) c.Rules.Insert(Math.Min(s.Was.Rules.IndexOf(r), c.Rules.Count), r);
            if (s.Was.Page != s.Now.Page || s.Was.Pages != s.Now.Pages) { c.Page = s.Was.Page; c.Pages = s.Was.Pages; rebuild = true; }
            return s.Name;
        }

        static bool Has(List<Rule> l, Rule r) { return l.Any(q => q.Kind == r.Kind && q.Value == r.Value && q.ZoneId == r.ZoneId); }

        static string Text(object o)
        {
            var a = o as int[];
            return a != null ? string.Join(",", a) : Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
        }

        // Убираем добавленное действием и возвращаем убранное им на прежние места
        public static List<string> Merge(List<string> cur, List<string> was, List<string> now)
        {
            if (was.SequenceEqual(now, Eq)) return cur;
            if (cur.SequenceEqual(now, Eq)) return was.ToList();
            List<string> r = cur.Where(p => was.Contains(p, Eq) || !now.Contains(p, Eq)).ToList();
            for (int i = 0; i < was.Count; i++)
                if (!now.Contains(was[i], Eq) && !r.Contains(was[i], Eq)) r.Insert(Math.Min(i, r.Count), was[i]);
            return r;
        }
    }
}
