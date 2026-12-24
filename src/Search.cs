using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Polki
{
    class Hit
    {
        public string Path, Label, Shelf;
        public int Rank, Used;
        public Zone Note; // найдена заметка, а не файл
    }

    // ---------- Поиск по всем полкам: появляется, когда полки показаны поверх окон ----------
    class FindBox : Window
    {
        const int Most = 60;
        readonly App app;
        readonly TextBox box = new TextBox();
        readonly TextBlock ghost = new TextBlock(), foot = new TextBlock();
        readonly StackPanel rows = new StackPanel();
        readonly ScrollViewer list = new ScrollViewer();
        readonly DispatcherTimer wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        readonly Brush fg, mark;
        List<Hit> hits = new List<Hit>();
        int at, gen;

        public FindBox(App app)
        {
            this.app = app;
            bool light = app.Light;
            fg = new SolidColorBrush(light ? Color.FromRgb(27, 31, 38) : Colors.White);
            Color c = SystemParameters.WindowGlassColor; c.A = 130; mark = new SolidColorBrush(c);
            Title = "Полки: поиск"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false; Topmost = true; Width = 560; SizeToContent = SizeToContent.Height; FontFamily = new FontFamily("Segoe UI"); FontSize = 13;

            box.FontSize = 18; box.BorderThickness = new Thickness(0); box.Background = Brushes.Transparent; box.Foreground = fg; box.CaretBrush = fg;
            box.Padding = new Thickness(0, 2, 0, 2); box.VerticalContentAlignment = VerticalAlignment.Center;
            ghost.Text = "Найти на полках"; ghost.FontSize = 18; ghost.Foreground = fg; ghost.Opacity = 0.45; ghost.IsHitTestVisible = false; ghost.VerticalAlignment = VerticalAlignment.Center; ghost.Margin = new Thickness(3, 0, 0, 0);
            var glass = new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, Foreground = fg, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2, 12, 0) };
            var line = new DockPanel { Margin = new Thickness(14, 9, 14, 9) };
            DockPanel.SetDock(glass, Dock.Left); line.Children.Add(glass);
            var input = new Grid(); input.Children.Add(ghost); input.Children.Add(box); line.Children.Add(input);

            list.Content = rows; list.MaxHeight = 396; list.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; list.Focusable = false; list.Margin = new Thickness(6, 0, 6, 0);
            list.Template = App.ScrollTemplate; list.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), App.ScrollStyle);
            foot.Foreground = fg; foot.Opacity = 0.55; foot.FontSize = 11.5; foot.Margin = new Thickness(16, 6, 16, 10); foot.Visibility = Visibility.Collapsed;
            var all = new StackPanel(); all.Children.Add(line); all.Children.Add(list); all.Children.Add(foot);
            Content = new Border
            {
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(light ? Color.FromArgb(60, 0, 0, 0) : Color.FromArgb(70, 255, 255, 255)),
                Background = new SolidColorBrush(light ? Color.FromArgb(248, 246, 247, 249) : Color.FromArgb(245, 28, 31, 37)), Child = all
            };

            Native.POINT p; Native.GetCursorPos(out p);
            Rect wa = App.WorkArea(p.X / App.Scale, p.Y / App.Scale);
            Left = wa.Left + (wa.Width - Width) / 2; Top = wa.Top + wa.Height * 0.12;
            SourceInitialized += delegate
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                Native.SetLong(h, -20, (IntPtr)((Native.GetLong(h, -20) | 0x80) & ~0x40000));
                Native2.Capture(h, !app.Cfg.NoCapture);
            };
            Loaded += delegate { Activate(); box.Focus(); };
            Activated += delegate { box.Focus(); };
            Closed += delegate { gen++; wait.Stop(); };
            box.TextChanged += delegate { ghost.Visibility = box.Text == "" ? Visibility.Visible : Visibility.Hidden; wait.Stop(); wait.Start(); };
            wait.Tick += delegate { wait.Stop(); Look(); };
            PreviewKeyDown += OnKey;
        }

        // Начали печатать, пока активна полка
        public void Put(string text) { Activate(); box.Focus(); box.Text += text; box.CaretIndex = box.Text.Length; }

        void OnKey(object s, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (e.Key == Key.Down) Move(1); else if (e.Key == Key.Up) Move(-1);
            else if (e.Key == Key.PageDown) Move(8); else if (e.Key == Key.PageUp) Move(-8);
            else if (e.Key == Key.Enter) Open(ctrl);
            else if (e.Key == Key.Escape) app.EndPeek(true);
            else return;
            e.Handled = true;
        }

        void Move(int by)
        {
            if (hits.Count == 0) return;
            at = Math.Max(0, Math.Min(rows.Children.Count - 1, at + by)); Paint();
            ((FrameworkElement)rows.Children[at]).BringIntoView();
        }

        void Open(bool reveal)
        {
            if (wait.IsEnabled) { wait.Stop(); Look(); } // нажали Enter раньше, чем список обновился
            if (at >= hits.Count) return;
            Hit h = hits[at];
            if (h.Note != null) { app.ShowNote(h.Note); return; }
            app.EndPeek();
            if (reveal && !Shell.IsVirtual(h.Path)) { Shell.Reveal(h.Path); return; }
            app.Used(h.Path); Shell.Open(h.Path, false);
        }

        void Look()
        {
            int my = ++gen;
            string text = box.Text.Trim();
            hits = OnShelves(app.Cfg, text); at = 0; Draw(text, true);
            if (text == "") return;
            // папки читаем в фоне: их содержимое добавится к найденному на полках
            var where = Folders(app.Cfg);
            var usage = new Dictionary<string, int>(app.Cfg.Usage);
            Task.Factory.StartNew(delegate
            {
                List<Hit> more = InFolders(where, text, usage, () => my != gen);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (my != gen) return;
                    var known = new HashSet<string>(hits.Select(h => h.Path), StringComparer.OrdinalIgnoreCase);
                    string now = at < hits.Count ? hits[at].Path : null;
                    hits = Sort(hits.Concat(more.Where(h => known.Add(h.Path))));
                    at = at == 0 ? 0 : Math.Max(0, hits.FindIndex(h => h.Path == now)); // выбранная строка остаётся выбранной
                    Draw(text, false);
                }));
            }, System.Threading.CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        // ---- сам поиск ----
        static Func<string, bool> Test(string text)
        {
            Func<string, bool> a = Finder.Words(text), b = Finder.Words(Finder.Swap(text));
            return n => a(n) || b(n);
        }

        // Сначала то, что начинается с набранного, потом начало любого слова, потом остальное
        static int RankOf(string label, string text)
        {
            int best = 3;
            foreach (string q in new[] { text, Finder.Swap(text) })
            {
                string w = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (w == null) continue;
                int i = label.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                while (i > 0 && char.IsLetterOrDigit(label[i - 1])) { int n = label.IndexOf(w, i + 1, StringComparison.OrdinalIgnoreCase); if (n < 0) { i = -2; break; } i = n; }
                best = Math.Min(best, i == 0 ? 0 : i > 0 ? 1 : 2);
            }
            return best;
        }

        static List<Hit> Sort(IEnumerable<Hit> l)
        {
            return l.OrderBy(h => h.Rank).ThenByDescending(h => h.Used).ThenBy(h => h.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static Hit Make(string path, string shelf, string text, Dictionary<string, int> usage)
        {
            int n; usage.TryGetValue(path, out n);
            string l = Shell.Label(path);
            return new Hit { Path = path, Label = l, Shelf = shelf, Rank = RankOf(l, text), Used = n };
        }

        public static List<Hit> OnShelves(Config c, string text)
        {
            var l = new List<Hit>();
            if (text == "") return l;
            Func<string, bool> ok = Test(text);
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Zone z in c.Zones.Where(q => q.Holds()))
                foreach (string p in z.Items)
                    if ((ok(Shell.Label(p)) || !Shell.IsVirtual(p) && ok(Path.GetFileName(p))) && known.Add(p)) l.Add(Make(p, z.Title, text, c.Usage));
            foreach (Zone z in c.Zones.Where(q => q.Note != null))
            {
                string line = z.Note.Split('\n').Select(s => s.Trim()).FirstOrDefault(ok);
                if (line == null && !ok(z.Title)) continue;
                l.Add(new Hit { Path = "note:" + z.Id, Label = line ?? z.Title, Shelf = z.Title, Rank = RankOf(line ?? z.Title, text), Note = z });
            }
            return Sort(l);
        }

        // Полки-папки и полки-поиски: где искать, при каких условиях, как называется полка
        public static List<Tuple<string, Cond, string>> Folders(Config c)
        {
            return c.Zones.Where(z => z.Folder != null).Select(z => Tuple.Create(z.Folder, z.Find == null ? null : Cond.Of(z), z.Title)).ToList();
        }

        public static List<Hit> InFolders(List<Tuple<string, Cond, string>> where, string text, Dictionary<string, int> usage, Func<bool> stale)
        {
            var l = new List<Hit>();
            Func<string, bool> ok = Test(text);
            foreach (var w in where)
            {
                if (stale()) break;
                try
                {
                    // у обычной папки ищем и внутри вложенных, у полки-поиска — среди найденного ею
                    IEnumerable<Entry> found = w.Item2 == null ? Finder.Scan(w.Item1, new Cond { Also = ok }, stale) : Finder.Scan(w.Item1, w.Item2, stale).Where(e => ok(Path.GetFileName(e.Path)));
                    l.AddRange(found.Select(e => Make(e.Path, w.Item3, text, usage)));
                }
                catch (DirectoryNotFoundException) { } // папка сейчас недоступна
                catch (Exception ex) { App.Log(ex); }
            }
            return l;
        }

        // ---- список ----
        void Draw(string text, bool searching)
        {
            rows.Children.Clear();
            foreach (Hit h in hits.Take(Most)) rows.Children.Add(Row(h));
            foot.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
            foot.Text = hits.Count == 0 ? (searching ? "Ищу…" : "Ничего не найдено")
                : (hits.Count > Most ? "Показаны первые " + Most + " из " + hits.Count + "  ·  " : "") + "Enter — открыть  ·  Ctrl+Enter — показать в папке  ·  Esc — закрыть";
            Paint();
        }

        Border Row(Hit h)
        {
            var d = new DockPanel { Height = 40 };
            var img = new Image { Width = 26, Height = 26, Margin = new Thickness(10, 0, 12, 0) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(img, Dock.Left); d.Children.Add(img);
            var on = new TextBlock { Text = h.Shelf, Foreground = fg, Opacity = 0.5, FontSize = 12, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
            DockPanel.SetDock(on, Dock.Right); d.Children.Add(on);
            d.Children.Add(new TextBlock { Text = h.Label, Foreground = fg, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            if (h.Note != null)
            {
                img.Visibility = Visibility.Hidden;
                var g = new Grid(); d.Children.Remove(img); g.Children.Add(img); DockPanel.SetDock(g, Dock.Left); d.Children.Insert(0, g);
                g.Children.Add(new TextBlock { Text = "\uE70B", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            }
            var r = new Border { Child = d, CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Tag = h, ToolTip = h.Note != null || Shell.IsVirtual(h.Path) ? null : h.Path };
            r.MouseMove += delegate { int i = rows.Children.IndexOf(r); if (i != at) { at = i; Paint(); } };
            r.MouseLeftButtonUp += delegate { at = rows.Children.IndexOf(r); Open((Keyboard.Modifiers & ModifierKeys.Control) != 0); };
            if (h.Note == null) Icons.Load(h.Path, (int)Math.Round(26 * App.Scale), -1, delegate(BitmapSource b) { img.Source = b; });
            return r;
        }

        void Paint() { for (int i = 0; i < rows.Children.Count; i++) ((Border)rows.Children[i]).Background = i == at ? mark : Brushes.Transparent; }
    }

    // ---------- Условия полки-поиска ----------
    class FindWindow : Window
    {
        readonly StackPanel p = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        readonly TextBox text = new TextBox { Padding = new Thickness(4, 4, 4, 4) };
        readonly ComboBox kind, days, size, where;
        readonly TextBlock count = new TextBlock { Margin = new Thickness(0, 10, 0, 12), Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        readonly DispatcherTimer wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        readonly Button ok;
        string named; // название из готового примера
        bool filling; int gen;

        // done получает условия, место поиска и название полки
        public FindWindow(Cond c, string folder, bool fresh, Action<Cond, string, string> done)
        {
            Title = fresh ? "Полки: новая полка-поиск" : "Полки: условия поиска"; Width = 470; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; Content = p;

            p.Children.Add(new TextBlock { Text = "Готовые примеры", Opacity = 0.75, Margin = new Thickness(0, 0, 0, 6) });
            var ready = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) }; p.Children.Add(ready);
            string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), down = Finder.Downloads() ?? "";
            Sample(ready, "Загрузки за 7 дней", new Cond { Days = 7 }, down);
            Sample(ready, "Скриншоты за 7 дней", new Cond { Text = "screenshot, скриншот, снимок экрана", Kind = "images", Days = 7 }, "");
            Sample(ready, "Файлы больше 1 ГБ", new Cond { MinMB = 1024 }, "");
            Sample(ready, "Документы за месяц", new Cond { Kind = "docs", Days = 30 }, "");

            p.Children.Add(new TextBlock { Text = "В названии есть", Margin = new Thickness(0, 0, 0, 4) }); p.Children.Add(text);
            p.Children.Add(new TextBlock { Text = "Через пробел — все слова, через запятую — любое из них, по типу файла — *.pdf. Можно оставить пустым.", TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 12) });
            kind = Combo("Что искать", Finder.Kinds.SelectMany(k => new[] { k[0], k[1] }).ToArray());
            days = Combo("Изменён или появился", "0", "когда угодно", "1", "за сутки", "7", "за 7 дней", "30", "за месяц", "365", "за год");
            size = Combo("Размер", "0", "любой", "10", "больше 10 МБ", "100", "больше 100 МБ", "1024", "больше 1 ГБ", "5120", "больше 5 ГБ");
            where = Combo("Где искать", "", "в моих папках", down, "в загрузках", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "на рабочем столе", "?", "выбрать папку…");
            where.ToolTip = "Мои папки: рабочий стол, загрузки, документы, картинки, музыка и видео";
            p.Children.Add(count);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var no = new Button { Content = "Отмена", Padding = new Thickness(14, 5, 14, 5), IsCancel = true };
            no.Click += delegate { Close(); };
            ok = new Button { Content = fresh ? "Создать полку" : "Сохранить", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
            ok.Click += delegate { Cond q = Now(); if (q.Empty) return; Close(); done(q, Val(where), named ?? q.Title(Val(where))); };
            bar.Children.Add(no); bar.Children.Add(ok); p.Children.Add(bar);

            Fill(c, folder ?? "", null);
            text.TextChanged += delegate { Changed(); };
            foreach (ComboBox b in new[] { kind, days, size }) b.SelectionChanged += delegate { Changed(); };
            string last = Val(where);
            where.SelectionChanged += delegate
            {
                if (filling || where.SelectedItem == null) return;
                if (Val(where) == "?")
                {
                    string f = App.AskFolder("Где искать?");
                    Pick(where, f ?? last);
                }
                last = Val(where); Changed();
            };
            wait.Tick += delegate { wait.Stop(); Count(); };
            Closed += delegate { gen++; wait.Stop(); };
            Loaded += delegate { Activate(); text.Focus(); text.SelectAll(); };
        }

        static string Val(ComboBox b) { return b.SelectedItem == null ? "" : (string)((ComboBoxItem)b.SelectedItem).Tag; }

        public Cond Now() { return new Cond { Text = text.Text.Trim(), Kind = Val(kind), Days = int.Parse(Val(days)), MinMB = int.Parse(Val(size)) }; }

        void Sample(Panel to, string name, Cond c, string folder)
        {
            var b = new Button { Content = name, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += delegate { Fill(c, folder, name); };
            to.Children.Add(b);
        }

        void Fill(Cond c, string folder, string name)
        {
            filling = true;
            text.Text = c.Text; Pick(kind, c.Kind); Pick(days, c.Days.ToString()); Pick(size, c.MinMB.ToString()); Pick(where, folder);
            filling = false; named = name;
            wait.Stop(); wait.Start();
        }

        void Changed() { if (filling) return; named = null; wait.Stop(); wait.Start(); }

        // Значение не из списка (своя папка) добавляется в него
        void Pick(ComboBox b, string v)
        {
            ComboBoxItem i = b.Items.Cast<ComboBoxItem>().FirstOrDefault(x => Shell.Same((string)x.Tag, v));
            if (i == null) { i = new ComboBoxItem { Tag = v, Content = b == where ? "в папке " + Shell.Label(v) : v, ToolTip = v }; b.Items.Insert(Math.Max(0, b.Items.Count - 1), i); }
            b.SelectedItem = i;
        }

        void Count()
        {
            Cond c = Now(); string f = Val(where); int my = ++gen;
            ok.IsEnabled = !c.Empty;
            if (c.Empty) { count.Text = "Задайте хотя бы одно условие."; return; }
            count.Text = "Считаю…";
            Task.Factory.StartNew(delegate
            {
                string t;
                try { int n = Finder.Scan(f, c, () => my != gen).Count; t = n == 0 ? "Сейчас ничего не подходит. Полка заполнится, когда появятся такие файлы." : "Сейчас подходит: " + n; }
                catch (Exception) { t = "Папка недоступна."; }
                Dispatcher.BeginInvoke(new Action(delegate { if (my == gen) count.Text = t; }));
            }, System.Threading.CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        ComboBox Combo(string t, params string[] items)
        {
            var d = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var b = new ComboBox { Width = 230 };
            for (int i = 0; i < items.Length; i += 2) b.Items.Add(new ComboBoxItem { Tag = items[i], Content = items[i + 1] });
            DockPanel.SetDock(b, Dock.Right); d.Children.Add(b);
            d.Children.Add(new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(d); return b;
        }
    }
}
