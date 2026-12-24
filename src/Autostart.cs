using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace Polki
{
    // ---------- Запуск вместе с Windows ----------
    // Обычная автозагрузка ждёт, пока Windows освободится: от полуминуты до нескольких минут.
    // Поэтому рядом с ней есть задача «при входе», она срабатывает сразу. Главной остаётся запись в автозагрузке:
    // её видно в диспетчере задач, и если отключить её там, задача тоже перестанет открывать программу.
    static class Autostart
    {
        const string Name = "Polki", Flag = "--auto";
        static string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        // Здесь Windows отмечает программы, которые отключили в диспетчере задач
        static string OffKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        static string TaskName = "Polki " + Environment.UserName;

        static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }
        static string Line { get { return "\"" + Exe + "\" " + Flag; } }

        static string Saved() { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k == null ? null : k.GetValue(Name) as string; }

        // Путь к программе из строки запуска
        static string PathOf(string line)
        {
            line = line.Trim();
            if (line.StartsWith("\"")) { int e = line.IndexOf('"', 1); return e < 0 ? line.Trim('"') : line.Substring(1, e - 1); }
            return line.EndsWith(Flag) ? line.Substring(0, line.Length - Flag.Length).Trim() : line;
        }

        public static bool On()
        {
            if (Saved() == null) return false;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(OffKey))
            {
                var off = k == null ? null : k.GetValue(Name) as byte[];
                return off == null || off.Length == 0 || (off[0] & 1) == 0; // нечётное — отключено
            }
        }

        public static void Set(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.SetValue(Name, Line); else k.DeleteValue(Name, false);
            if (on) using (RegistryKey k = Registry.CurrentUser.OpenSubKey(OffKey, true)) if (k != null) k.DeleteValue(Name, false); // снова разрешаем
            Task(on);
        }

        // Папку перенесли или запись осталась от прежней версии. Чужую живую копию не трогаем
        public static void Mend()
        {
            try
            {
                string was = Saved();
                if (was == null) return;
                string path = PathOf(was);
                if (!Shell.Same(path, Exe) && File.Exists(path)) return;
                if (was != Line) using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true)) k.SetValue(Name, Line);
                Task(On());
            }
            catch (Exception ex) { App.Log(ex); }
        }

        // Служба недоступна или запрещена — не беда, останется обычная автозагрузка
        static void Task(bool on)
        {
            try
            {
                dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                s.Connect();
                dynamic root = s.GetFolder("\\");
                string now = TaskPath(root);
                if (!on) { if (now != null) root.DeleteTask(TaskName, 0); return; }
                if (Shell.Same(now, Exe)) return;
                string me = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value; // код пользователя надёжнее имени
                dynamic t = s.NewTask(0);
                t.RegistrationInfo.Description = "Открывает «Полки» сразу после входа в Windows. Выключается в настройках программы.";
                t.Settings.DisallowStartIfOnBatteries = false; t.Settings.StopIfGoingOnBatteries = false; // ноутбук без зарядки
                t.Settings.ExecutionTimeLimit = "PT0S"; t.Settings.Priority = 5; t.Settings.MultipleInstances = 2;
                dynamic at = t.Triggers.Create(9); at.UserId = me; // вход именно этого пользователя
                dynamic run = t.Actions.Create(0); run.Path = Exe; run.Arguments = Flag; run.WorkingDirectory = Path.GetDirectoryName(Exe);
                t.Principal.UserId = me; t.Principal.LogonType = 3; t.Principal.RunLevel = 0; // без прав администратора
                root.RegisterTaskDefinition(TaskName, t, 6, null, null, 3);
            }
            catch (Exception ex) { App.Log(ex); }
        }

        // Что сейчас запускает задача; null — задачи нет
        static string TaskPath(dynamic root)
        {
            try { return root.GetTask(TaskName).Definition.Actions.Item(1).Path; }
            catch (Exception) { return null; }
        }

        // Программу открыла Windows. false — автозапуск отключили, открываться не нужно
        public static bool Allowed()
        {
            if (On()) return true;
            Task(false);
            return false;
        }

        // Сразу после входа рабочего стола ещё может не быть
        public static void WaitDesktop()
        {
            var w = Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < 90000)
            {
                IntPtr v = DesktopIcons.DefView();
                if (v != IntPtr.Zero && Native.FindWindow("Shell_TrayWnd", null) != IntPtr.Zero && Native.FindWindowEx(v, IntPtr.Zero, "SysListView32", null) != IntPtr.Zero) return;
                Thread.Sleep(100);
            }
        }

        // Сколько прошло после появления проводника, то есть после входа
        public static string Report()
        {
            string when = DateTime.Now.ToString("dd.MM.yyyy") + " в " + DateTime.Now.ToString("HH:mm");
            try
            {
                Process me = Process.GetCurrentProcess();
                DateTime shell = Process.GetProcessesByName("explorer").Where(p => p.SessionId == me.SessionId).Min(p => p.StartTime);
                double s = (DateTime.Now - shell).TotalSeconds;
                if (s >= 0 && s < 1800) when += ", через " + Math.Max(1, (int)Math.Round(s)) + " с после входа в Windows";
            }
            catch (Exception ex) { App.Log(ex); }
            return when;
        }
    }
}
