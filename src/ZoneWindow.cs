using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VB = Microsoft.VisualBasic;

namespace Polki
{
    class Entry
    {
        public string Path, Label, Type = "";
        public bool Dir, Found = true;
        public long Size; public DateTime Date;

        public Entry(string p)
        {
            Path = p; Label = Shell.Label(p);
            if (Shell.IsVirtual(p)) return;
            if (Net.Dead(p)) { Found = false; return; }
            var time = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                Dir = Directory.Exists(p);
                var i = Dir ? (FileSystemInfo)new DirectoryInfo(p) : new FileInfo(p);
                Found = i.Exists;
                if (Found) { Date = i.LastWriteTime; if (!Dir) Size = ((FileInfo)i).Length; }
                Type = TypeOf();
            }
            catch { Found = false; }
            if (!Found) Net.Failed(p, time.ElapsedMilliseconds);
        }

        // Файл с другого компьютера: показываем сразу, а есть ли он, выясним позже
        public static Entry Later(string p) { return new Entry(p, true); }
        Entry(string p, bool later) { Path = p; Label = Shell.Label(p); Type = TypeOf(); }

        // Сведения уже получены при обходе папки, второй раз к диску не обращаемся
        public Entry(FileSystemInfo i)
        {
            Path = i.FullName; Label = Shell.Label(Path); Dir = i is DirectoryInfo;
            Date = i.LastWriteTime; if (!Dir) Size = ((FileInfo)i).Length;
            Type = TypeOf();
        }

        string TypeOf() { return Dir ? "Папка" : System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant(); }

        public string SizeText
        {
            get { return Dir || Shell.IsVirtual(Path) ? "" : Size < 1024 ? Size + " Б" : Size < 1048576 ? Size / 1024 + " КБ" : Size < 1L << 30 ? Size / 1048576 + " МБ" : (Size / 1073741824.0).ToString("0.0") + " ГБ"; }
        }
    }

    class ZoneWindow : Window
    {
        const double SnapDist = 10;
        const string DragFormat = "PolkiItem";
        public static readonly string[] ColorNames = { "Графит", "Морская волна", "Лес", "Слива", "Кирпич", "Песок" };
        static readonly int[] Backs = { 0x20242B, 0x123A46, 0x1D3A2A, 0x38233F, 0x46251F, 0x453A22 };
        static readonly int[] Accents = { 0x9AA7B8, 0x4CC3D9, 0x6CCB8B, 0xC58BD8, 0xF08A6C, 0xE6C063 };
        static Color C(int rgb) { return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb); }
        static int Mix(int a, int b, double k)
        {
            int r = 0;
            for (int s = 0; s <= 16; s += 8) r |= (int)((a >> s & 255) * (1 - k) + (b >> s & 255) * k) << s;
            return r;
        }

        public readonly Zone Z;      // место и оформление окна
        public Zone Cur;             // содержимое открытой вкладки
        readonly App app;
        readonly Border panel = new Border(), stripe = new Border();
        readonly Grid header = new Grid();
        readonly DockPanel row = new DockPanel { LastChildFill = false };
        readonly Border band = App.NewBand();
        HashSet<string> pickBase = new HashSet<string>();
        Point pickFrom; bool picking; string anchor;
        Brush back1, edge1, fg = Brushes.White;
        Color tone;
        bool light, wasDocked;
        TextBlock[] glyphs;
        readonly List<Action<int>> maskers = new List<Action<int>>();
        readonly Dictionary<string, TextBlock> labels = new Dictionary<string, TextBlock>(StringComparer.OrdinalIgnoreCase);
        Dictionary<ZoneWindow, Point> together;
        bool Fixed { get { return app.Cfg.Locked || Z.Locked; } }
        double Gap { get { return app.Cfg.Gap; } }
        readonly Grid tabs = new Grid();
        readonly List<TextBlock> names = new List<TextBlock>(); // названия вкладок
        Border plate; Brush plate1;                             // плашка открытой вкладки
        readonly DockPanel heads = new DockPanel { Height = 24, Margin = new Thickness(8, 0, 10, 2), Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
        readonly List<FrameworkElement>[] cells = { new List<FrameworkElement>(), new List<FrameworkElement>(), new List<FrameworkElement>() };
        double spare; // свободное место, которое ещё можно отдать столбцам
        readonly TextBlock hint = new TextBlock(), back = Glyph("\u2190", "Назад");
        readonly TextBox editor = new TextBox(), search = new TextBox();
        readonly TextBox memo = new TextBox(); // текст заметки
        bool memoLoading;
        readonly ScrollViewer scroll = new ScrollViewer();
        readonly DispatcherTimer refresh = Timer(400), hover = Timer(220), rescan = Timer(2500), aging = Timer(30 * 60000);
        bool broken; // папка не открылась: будем пробовать снова
        readonly HashSet<string> selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Panel tiles = new WrapPanel();
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        bool dragging, moved, editing, expanded, menuOpen;
        string cwd;
        Zone pressed;
        IntPtr handle;
        Native.POINT dragFrom; double dragX, dragY;
        int generation, accent;

        static DispatcherTimer Timer(int ms) { return new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; }
        static TextBlock Glyph(string g, string tip)
        {
            return new TextBlock
            {
                Text = g, FontSize = 16, Foreground = Brushes.White, Opacity = 0.75, Width = 26, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip
            };
        }

        bool Collapsed2 { get { return Z.Rolled && !expanded && !Z.Bare; } }
        double HeaderH { get { return Z.Bare ? 0 : Math.Max(24, Z.HeadH); } }

        public ZoneWindow(App app, Zone z)
        {
            this.app = app; Z = z;
            Cur = app.TabsOf(z).FirstOrDefault(t => t.Id == z.Active) ?? z;
            cwd = Root(Cur);
            Title = "Полки: " + z.Title;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            MinWidth = 150; MinHeight = HeaderH; AllowDrop = true;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 12;

            header.Background = Brushes.Transparent;
            stripe.Width = 4; stripe.Height = 16; stripe.CornerRadius = new CornerRadius(2); stripe.Margin = new Thickness(12, 0, 6, 0);
            editor.Visibility = Visibility.Collapsed; editor.Margin = new Thickness(22, 5, 60, 5); editor.MaxLength = 60;
            editor.VerticalContentAlignment = VerticalAlignment.Center;
            TextBlock find = Glyph("\u2315", "Поиск"), menuBtn = Glyph("\u22EF", "Меню полки");
            glyphs = new[] { back, find, menuBtn, hint };
            DockPanel.SetDock(stripe, Dock.Left); DockPanel.SetDock(back, Dock.Left);
            DockPanel.SetDock(menuBtn, Dock.Right); DockPanel.SetDock(find, Dock.Right);
            row.Children.Add(stripe); row.Children.Add(back); row.Children.Add(menuBtn); row.Children.Add(find);
            header.Children.Add(row); header.Children.Add(tabs); header.Children.Add(editor);

            search.Visibility = Visibility.Collapsed; search.Margin = new Thickness(12, 0, 12, 6); search.Padding = new Thickness(4, 3, 4, 3);
            hint.Foreground = Brushes.White; hint.Opacity = 0.6; hint.TextWrapping = TextWrapping.Wrap;
            hint.TextAlignment = TextAlignment.Center; hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(20); hint.IsHitTestVisible = false;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; scroll.Focusable = false;
            scroll.Background = Brushes.Transparent; scroll.Template = App.ScrollTemplate;
            scroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), App.ScrollStyle);

            var dock = new DockPanel();
            DockPanel.SetDock(header, Dock.Top); DockPanel.SetDock(search, Dock.Top); DockPanel.SetDock(heads, Dock.Top);
            var body = new Grid(); body.Children.Add(scroll); body.Children.Add(memo); body.Children.Add(hint); SetupNote();
            var over1 = new Canvas { IsHitTestVisible = false, ClipToBounds = true }; over1.Children.Add(band); body.Children.Add(over1);
            dock.Children.Add(header); dock.Children.Add(search); dock.Children.Add(heads); dock.Children.Add(body);
            panel.BorderThickness = new Thickness(1); panel.Child = dock;
            Content = panel;

            header.MouseLeftButtonDown += HeaderDown;
            header.MouseMove += HeaderMove;
            header.MouseLeftButtonUp += delegate { header.ReleaseMouseCapture(); };
            header.LostMouseCapture += delegate { HeaderUp(); };
            Button(menuBtn, ShowMenu); Button(find, ToggleSearch);
            Button(back, delegate { Go(Path.GetDirectoryName(cwd)); });
            MouseRightButtonUp += delegate(object s, MouseButtonEventArgs e) { if (!e.Handled && !editing) { e.Handled = true; ShowMenu(); } };
            // рамка выделения начинается с пустого места полки
            body.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.OriginalSource is System.Windows.Shapes.Shape) return;
                app.Unselect(this); Activate();
                StartPick((Keyboard.Modifiers & ModifierKeys.Control) != 0);
                pickFrom = e.GetPosition(tiles); picking = body.CaptureMouse();
            };
            body.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!picking) return;
                double y = e.GetPosition(scroll).Y; // у края список прокручивается сам
                if (y > scroll.ActualHeight) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 16); else if (y < 0) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 16);
                Point p = e.GetPosition(tiles);
                if (band.Visibility != Visibility.Visible && Math.Abs(p.X - pickFrom.X) < 4 && Math.Abs(p.Y - pickFrom.Y) < 4) return;
                var r = new Rect(pickFrom, p);
                Point at = tiles.TranslatePoint(r.TopLeft, over1);
                Canvas.SetLeft(band, at.X); Canvas.SetTop(band, at.Y); band.Width = r.Width; band.Height = r.Height; band.Visibility = Visibility.Visible;
                Pick(r, tiles);
            };
            body.MouseLeftButtonUp += delegate { body.ReleaseMouseCapture(); };
            body.LostMouseCapture += delegate { picking = false; band.Visibility = Visibility.Collapsed; };
            editor.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) EndRename(true); else if (e.Key == Key.Escape) EndRename(false);
            };
            editor.LostKeyboardFocus += delegate { EndRename(true); };
            search.TextChanged += delegate { refresh.Stop(); refresh.Start(); };
            search.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) ToggleSearch(); };
            KeyDown += OnKey;
            TextInput += delegate(object s, TextCompositionEventArgs e)
            {
                if (!app.Peeking || editing || search.IsKeyboardFocusWithin || memo.IsKeyboardFocused || e.Text.Trim() == "" || char.IsControl(e.Text[0])) return;
                e.Handled = true; app.TypeInPeek(e.Text);
            };
            MouseEnter += delegate { Hovered(); }; MouseLeave += delegate { Hovered(); };
            hover.Tick += delegate { hover.Stop(); ApplyHover(); };
            DragEnter += delegate { Hovered(); };
            DragOver += OnZoneDragOver;
            Drop += OnZoneDrop;
            refresh.Tick += delegate { refresh.Stop(); Fill(); }; rescan.Tick += delegate { if (editing || picking || dragging || menuOpen) return; rescan.Stop(); if (broken) Watch(); Fill(true); }; // пользователю под руку не перерисовываем
            aging.Tick += delegate { if (Cur.Find == null || Cur.Days == 0) aging.Stop(); else if (!rescan.IsEnabled) rescan.Start(); }; // «за 7 дней» — со временем файлы устаревают
            SourceInitialized += OnSource;
            Closed += delegate { refresh.Stop(); rescan.Stop(); aging.Stop(); hover.Stop(); generation++; Unwatch(); };

            LocationChanged += delegate { Repaint(); }; SizeChanged += delegate { Repaint(); FitCells(); FitCols(); };

            Look(); Place(); Watch(); Fill();
        }

        static void Button(TextBlock b, Action act)
        {
            b.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; act(); };
        }

        // ---- окно ----
        void OnSource(object s, EventArgs e)
        {
            handle = new WindowInteropHelper(this).Handle;
            Native.SetLong(handle, -20, (IntPtr)((Native.GetLong(handle, -20) | 0x80) & ~0x40000)); // нет в Alt+Tab и на панели задач
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero) Native.SetLong(handle, -8, progman); // остаёмся видимыми при Win+D
            HwndSource.FromHwnd(handle).AddHook(Hook);
            Native2.NotFullscreen(handle);
            Layer(); Native2.Capture(handle, !app.Cfg.NoCapture);
        }

        public void Layer()
        {
            if (handle != IntPtr.Zero) Native.SetWindowPos(handle, (IntPtr)(app.Peeking ? -1 : 1), 0, 0, 0, 0, 0x213);
        }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x46 && !app.Peeking) // WM_WINDOWPOSCHANGING: всегда под остальными окнами
            {
                var p = (Native.WINDOWPOS)Marshal.PtrToStructure(l, typeof(Native.WINDOWPOS));
                if ((p.flags & 4) == 0) { p.after = (IntPtr)1; p.flags |= 0x200; Marshal.StructureToPtr(p, l, false); }
            }
            else if (msg == 0x47) // порядок окон сменился: поверхность стола должна остаться под полками
            {
                var p = (Native.WINDOWPOS)Marshal.PtrToStructure(l, typeof(Native.WINDOWPOS));
                if ((p.flags & 4) == 0) app.SinkSurface();
            }
            else if (msg == 0x112 && (((long)w & 0xFFF0) == 0xF020 || ((long)w & 0xFFF0) == 0xF030)) handled = true;
            else if (msg == 0x232) { FitSize(); StoreBounds(); }
            else if (msg == 0x117 || msg == 0x2B || msg == 0x2C) ShellMenu.Message(msg, w, l);
            else if (msg == 0x84 && !Fixed && !Z.Bare)
            {
                Native.RECT r; Native.GetWindowRect(h, out r);
                int x = (short)((long)l & 0xFFFF), y = (short)(((long)l >> 16) & 0xFFFF);
                int b = (int)(6 * App.Scale);
                bool L = x < r.L + b, R = x >= r.R - b, T = y < r.T + b && !Collapsed2, B = y >= r.B - b && !Collapsed2;
                int hit = T && L ? 13 : T && R ? 14 : B && L ? 16 : B && R ? 17 : L ? 10 : R ? 11 : T ? 12 : B ? 15 : 0;
                if (hit != 0) { handled = true; return (IntPtr)hit; }
            }
            return IntPtr.Zero;
        }

        public void Look()
        {
            int bg, i = Math.Min(Backs.Length - 1, Z.Color);
            if (i >= 0) { bg = Backs[i]; accent = Accents[i]; }
            else { bg = Z.Color == -2 ? Native2.WallpaperColor() : Z.Custom; accent = Mix(bg, 0xFFFFFF, 0.55); }
            light = app.Light && !Z.Bare && Z.Opacity > 35; // на прозрачной полке читается только белый текст
            if (light) { bg = Mix(i >= 0 ? accent : bg, 0xFFFFFF, 0.8); accent = Mix(accent, 0, 0.25); }
            fg = light ? new SolidColorBrush(C(0x1B1F26)) : Brushes.White;
            foreach (TextBlock g in glyphs) g.Foreground = fg;
            glyphs[1].Visibility = Cur.Note == null ? Visibility.Visible : Visibility.Collapsed; // в заметке искать нечего
            Color c = C(bg); c.A = (byte)(255 * Math.Max(1, Math.Min(100, Z.Opacity)) / 100);
            if (light) c.A = Math.Max(c.A, (byte)230);
            tone = c; back1 = MakeBack();
            if (handle != IntPtr.Zero) Native2.Capture(handle, !app.Cfg.NoCapture);
            panel.CornerRadius = new CornerRadius(Z.Blur ? Math.Min(8, Z.Corner) : Z.Corner);
            Color a = C(accent); stripe.Background = new SolidColorBrush(a);
            a.A = 90; edge1 = new SolidColorBrush(a);
            header.Height = HeaderH; MinHeight = HeaderH;
            panel.BorderThickness = new Thickness(Z.Bare ? 0 : 1);

            // вкладки: одинаковой ширины, открытая лежит на плашке; единственное название — просто текст
            List<Zone> all = app.TabsOf(Z);
            bool plates = all.Count > 1 && Z.TabLook == 1;
            Panel strip = plates ? (Panel)new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 } : new StackPanel { Orientation = Orientation.Horizontal };
            tabs.Children.Clear(); names.Clear(); plate = null; tabs.Children.Add(strip);
            plate1 = new SolidColorBrush(light ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(38, 255, 255, 255));
            Brush faint = new SolidColorBrush(light ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(16, 255, 255, 255));
            tabs.HorizontalAlignment = plates ? HorizontalAlignment.Stretch : Z.TitleCenter ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            tabs.VerticalAlignment = plates ? VerticalAlignment.Stretch : VerticalAlignment.Center;
            foreach (Zone t in all)
            {
                Zone tab = t;
                bool on = t == Cur;
                string tip = t.Find != null ? "Поиск: " + Cond.Of(t).Title(t.Folder) : on ? cwd : t.Folder;
                var b = new TextBlock
                {
                    Tag = t, Text = on && cwd != null && !Shell.Same(cwd, t.Folder) ? Shell.Label(cwd) : t.Title, ToolTip = tip,
                    Foreground = fg, FontFamily = new FontFamily(Z.Font), FontSize = Z.TitleSize, FontWeight = FontWeights.SemiBold, Opacity = on ? 1 : 0.55,
                    TextTrimming = TextTrimming.CharacterEllipsis, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(0, 0, 14, 0),
                    Background = Brushes.Transparent
                };
                if (t.Folder != null && Z.FolderMark) // значок папки или поиска перед названием
                {
                    string name = b.Text; b.Text = "";
                    b.Inlines.Add(new System.Windows.Documents.Run(t.Find != null ? "\uE721" : "\uE8D5") { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontWeight = FontWeights.Normal, FontSize = Z.TitleSize - 1 });
                    b.Inlines.Add(new System.Windows.Documents.Run("  " + name));
                }
                FrameworkElement item = b;
                if (plates)
                {
                    b.Margin = new Thickness(8, 0, 8, 0); b.HorizontalAlignment = HorizontalAlignment.Center; b.VerticalAlignment = VerticalAlignment.Center;
                    var box = new Border { Tag = t, Child = b, ToolTip = tip ?? t.Title, Margin = new Thickness(1, 4, 1, 4), CornerRadius = new CornerRadius(Math.Min(6, Z.Corner)), Background = Brushes.Transparent };
                    if (on) plate = box;
                    else { box.MouseEnter += delegate { box.Background = faint; }; box.MouseLeave += delegate { box.Background = Brushes.Transparent; }; }
                    item = box;
                }
                else b.MaxWidth = 260;
                item.AllowDrop = true;
                item.DragEnter += delegate { if (tab != Cur) Dispatcher.BeginInvoke(new Action(delegate { Select(tab); })); };
                names.Add(b); strip.Children.Add(item);
            }            back.Visibility = cwd != null && !Shell.Same(cwd, Cur.Folder) ? Visibility.Visible : Visibility.Collapsed;
            // название по центру считаем от всей ширины полки
            tabs.Margin = Z.TitleCenter && !plates ? new Thickness(all.Count > 1 ? 60 : 14, 0, all.Count > 1 ? 46 : 0, 0) : new Thickness(back.Visibility == Visibility.Visible ? 48 : 22, 0, 56, 0);
            ApplyHover();
        }

        // Матовый фон: сильно уменьшенные обои, растянутые до размеров экрана, и поверх них цвет полки
        Brush MakeBack()
        {
            BitmapSource wall = Z.Matte ? Native2.Wallpaper() : null;
            if (wall == null) return new SolidColorBrush(tone);
            double x = double.IsNaN(Left) ? Z.X : Left, y = double.IsNaN(Top) ? Z.Y : Top;
            var r = new Rect(0, 0, Math.Max(1, ActualWidth > 0 ? ActualWidth : Z.W), Math.Max(1, ActualHeight > 0 ? ActualHeight : Z.H));
            Rect s = App.ScreenArea(x + r.Width / 2, y + r.Height / 2);
            var g = new DrawingGroup { ClipGeometry = new RectangleGeometry(r) };
            RenderOptions.SetBitmapScalingMode(g, BitmapScalingMode.HighQuality);
            g.Children.Add(new ImageDrawing(wall, new Rect(s.Left - x, s.Top - y, s.Width, s.Height)));
            Color t = tone; t.A = (byte)(t.A * (light ? 0.92 : 0.85));
            g.Children.Add(new GeometryDrawing(new SolidColorBrush(t), null, new RectangleGeometry(r)));
            return new DrawingBrush(g) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = r, ViewportUnits = BrushMappingMode.Absolute, Viewport = r };
        }

        void Repaint()
        {
            if (!Z.Matte || Z.Bare) return;
            bool on = panel.Background == back1;
            back1 = MakeBack();
            if (on) panel.Background = back1;
        }

        void Hovered() { hover.Stop(); hover.Start(); }

        public void ApplyHover()
        {
            bool over = IsMouseOver || menuOpen || editing || dragging || picking || IsKeyboardFocusWithin && search.IsVisible || memo.IsKeyboardFocused;
            bool quiet = Z.Clean && !over && !app.Peeking;
            header.Opacity = Z.TitleHover && !over ? 0 : 1;
            panel.Opacity = Z.Dim && !over && !app.Peeking ? 0.4 : 1;
            row.Opacity = quiet ? 0 : 1;
            // пока видно одно название, размывать под полкой нечего
            if (handle != IntPtr.Zero) Native2.Blur(handle, Z.Blur && !Z.Bare && !quiet, Z.Corner == 0 ? 1 : 2);
            // почти нулевая непрозрачность нужна, чтобы полка замечала курсор
            panel.Background = Z.Bare ? null : quiet ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) : back1;
            panel.BorderBrush = app.Marked.Contains(this) ? Brushes.White : Z.Bare || quiet || !Z.Outline ? Brushes.Transparent : edge1;
            foreach (TextBlock b in names) b.Foreground = quiet ? Brushes.White : fg;
            if (plate != null) plate.Background = quiet ? Brushes.Transparent : plate1;

            string r = app.Cfg.Reveal;
            int mask = (Z.Private || app.Cfg.Private) && !(r == "hover" ? over : r == "desktop" && app.DesktopActive) ? app.Cfg.Mask : 0;
            foreach (Action<int> m in maskers) m(mask);
            tabs.Opacity = (mask & 4) != 0 ? 0 : 1;
            hint.Text = Z.Bare ? "" : emptyText;

            if (!over && app.Cfg.PortalRoot && cwd != null && !Shell.Same(cwd, Cur.Folder) && search.Text == "") Go(Cur.Folder);
            // раскрытая любым способом полка остаётся открытой, пока на ней курсор
            bool open = Z.Rolled && over && (app.Cfg.HoverExpand || expanded);
            if (open != expanded && !dragging) Expand(open);
        }

        void Expand(bool open)
        {
            expanded = open;
            Place();
            if (open && !app.Peeking) // раскрытая полка лежит поверх соседних
                foreach (ZoneWindow o in app.Shelves) if (o != this) o.Layer();
        }

        // Размер, кратный целому числу значков
        void FitSize()
        {
            if (!app.Cfg.FitIcons || Z.Bare || Collapsed2 || Cur.View != 0) return;
            double cw = Cell2 ? Cur.CellW : Cur.IconSize + 40, ch = Cell2 ? Cur.CellH : Cur.IconSize + 48, pw = Cell2 ? 2 : 20, ph = HeaderH + (Cell2 ? 2 : 10);
            Width = Math.Max(1, Math.Round((ActualWidth - pw) / cw)) * cw + pw;
            Height = Math.Max(1, Math.Round((ActualHeight - ph) / ch)) * ch + ph;
            UpdateLayout();
        }

        // Сохранённое место не меняем: при возврате монитора полка вернётся туда же.
        public void Place()
        {
            scroll.VerticalScrollBarVisibility = Z.Bare ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            if (Z.Bare)
            {
                Rect area = App.WorkArea(Z.X + 1, Z.Y + 1);
                bool on = area.Contains(new Point(Z.X + 1, Z.Y + 1));
                Width = Math.Max(MinWidth, Z.W); Height = Math.Max(90, Z.H);
                Left = on ? Z.X : area.Left; Top = on ? Z.Y : area.Top;
                scroll.Visibility = Visibility.Visible;
                return;
            }
            double w = Math.Max(MinWidth, Z.W), h = Collapsed2 ? HeaderH : Math.Max(90, Z.H);
            Rect wa = App.WorkArea(Z.X + w / 2, Z.Y + HeaderH / 2);
            w = Math.Min(w, wa.Width); h = Math.Min(h, wa.Height);
            Width = w; Height = h;
            Left = Math.Max(wa.Left, Math.Min(Z.X, wa.Right - w));
            Top = Math.Max(wa.Top, Math.Min(Z.Y, wa.Bottom - h));
            scroll.Visibility = hint.Visibility = Collapsed2 ? Visibility.Collapsed : Visibility.Visible;
            memo.Visibility = Cur.Note != null && !Collapsed2 && !Z.Bare ? Visibility.Visible : Visibility.Collapsed;
            ShowHeads();
        }

        void StoreBounds()
        {
            app.Step("перемещение полки");
            Z.X = Left; Z.Y = Top; Z.W = ActualWidth;
            if (!Collapsed2) Z.H = Math.Max(90, ActualHeight);
            app.RememberLayout(Z); app.Save();
        }

        void ToggleRoll() { if (Z.Bare || Z.Locked) return; Z.Rolled = !Z.Rolled; expanded = false; Place(); app.Save(); }

        // ---- перемещение, вкладки ----
        void HeaderDown(object s, MouseButtonEventArgs e)
        {
            if (editing) return;
            if (e.ClickCount == 2) { ToggleRoll(); return; }
            if (Keyboard.Modifiers == ModifierKeys.Control) { app.Mark(this, !app.Marked.Contains(this)); return; }
            if (!app.Marked.Contains(this)) app.ClearMarks();
            together = app.Marked.Where(o => o != this && !o.Z.Locked).ToDictionary(o => o, o => new Point(o.Left, o.Top));
            wasDocked = Docked();
            pressed = TabAt(e.OriginalSource as DependencyObject);
            moved = false;
            Native.GetCursorPos(out dragFrom); dragX = Left; dragY = Top;
            dragging = header.CaptureMouse();
        }

        // Вкладка, на которую пришёлся щелчок: на название, значок или саму плашку
        Zone TabAt(DependencyObject d)
        {
            while (d != null && d != header)
            {
                var f = d as FrameworkElement;
                if (f != null && f.Tag is Zone) return (Zone)f.Tag;
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        void HeaderMove(object s, MouseEventArgs e)
        {
            if (!dragging || Fixed) return;
            Native.POINT p; Native.GetCursorPos(out p);
            if (!moved && Math.Abs(p.X - dragFrom.X) < 4 && Math.Abs(p.Y - dragFrom.Y) < 4) return;
            moved = true;
            double x = dragX + (p.X - dragFrom.X) / App.Scale, y = dragY + (p.Y - dragFrom.Y) / App.Scale;
            Rect wa = App.WorkArea(p.X / App.Scale, p.Y / App.Scale);
            double w = ActualWidth, h = ActualHeight;
            var xs = new List<double> { wa.Left, wa.Right - w, wa.Left + Gap, wa.Right - w - Gap };
            var ys = new List<double> { wa.Top, wa.Bottom - h, wa.Top + Gap, wa.Bottom - h - Gap };
            foreach (ZoneWindow o in app.Shelves)
            {
                if (o == this || !o.IsVisible || o.Z.Bare || together.ContainsKey(o)) continue;
                xs.Add(o.Left); xs.Add(o.Left + o.ActualWidth - w); xs.Add(o.Left + o.ActualWidth + Gap); xs.Add(o.Left - w - Gap);
                ys.Add(o.Top); ys.Add(o.Top + o.ActualHeight - h); ys.Add(o.Top + o.ActualHeight + Gap); ys.Add(o.Top - h - Gap);
            }
            Left = app.Cfg.Snap ? Snap(x, xs) : x; Top = app.Cfg.Snap ? Snap(y, ys) : y;
            foreach (var o in together) { o.Key.Left = o.Value.X + Left - dragX; o.Key.Top = o.Value.Y + Top - dragY; }
            if (together.Count > 0) return;
            ZoneWindow t = Under();
            panel.Opacity = t != null ? 0.5 : 1; // подсказка: отпустите — станет вкладкой
        }

        // Полка, на заголовок которой наведён курсор
        ZoneWindow Under()
        {
            Native.POINT p; Native.GetCursorPos(out p);
            double x = p.X / App.Scale, y = p.Y / App.Scale;
            return app.Shelves.FirstOrDefault(o => o != this && o.IsVisible && !o.Z.Bare && x > o.Left && x < o.Left + o.ActualWidth && y > o.Top && y < o.Top + o.HeaderH);
        }

        void HeaderUp()
        {
            if (!dragging) return;
            dragging = false;
            if (!moved)
            {
                if (pressed != null && pressed != Cur) Select(pressed);
                if (Collapsed2 && app.Cfg.ClickExpand) Expand(true);
                return;
            }
            if (together.Count > 0)
            {
                foreach (ZoneWindow o in together.Keys) o.StoreBounds();
                StoreBounds(); Hovered();
                return;
            }
            ZoneWindow t = Under();
            if (t != null) { app.Merge(Z, t.Z); return; }
            StoreBounds();
            if (app.Cfg.DockRoll && !Z.Rolled && !wasDocked && Docked()) // у края экрана полка сворачивается сама
            {
                Rect wa = App.WorkArea(Left + ActualWidth / 2, Top + HeaderH / 2);
                if (Top > wa.Top + Gap + 1) Z.Y = Top + ActualHeight - HeaderH;
                Z.Rolled = true; expanded = false; Place();
                app.RememberLayout(Z); app.Save();
            }
            Hovered();
        }

        // Прижата к верхнему или нижнему краю рабочей области
        bool Docked()
        {
            Rect wa = App.WorkArea(Left + ActualWidth / 2, Top + HeaderH / 2);
            return Top <= wa.Top + Gap + 1 || Top + ActualHeight >= wa.Bottom - Gap - 1;
        }

        static double Snap(double v, List<double> to)
        {
            double best = to.OrderBy(t => Math.Abs(t - v)).First();
            return Math.Abs(best - v) <= SnapDist ? best : v;
        }

        public void Select(Zone t)
        {
            Cur = t; Z.Active = t.Id; cwd = Root(t);
            selected.Clear(); search.Text = ""; search.Visibility = Visibility.Collapsed;
            if (t.Find != null) Show(new List<Entry>()); // пока идёт поиск, чужое содержимое не показываем
            scroll.ScrollToTop(); Look(); Watch(); Fill(); app.Save();
        }

        // ---- содержимое ----
        void Go(string dir)
        {
            cwd = dir; selected.Clear(); scroll.ScrollToTop(); Look(); Watch(); Fill();
        }

        // Папка, которую показывает вкладка; у поиска её нет: найденное лежит в разных местах
        static string Root(Zone t) { return t.Find != null ? null : t.Folder; }

        int watching;
        void Unwatch()
        {
            watching++;
            FileSystemWatcher[] old = watchers.ToArray();
            watchers.Clear();
            if (old.Length > 0) Task.Factory.StartNew(delegate { foreach (FileSystemWatcher w in old) w.Dispose(); });
        }

        // Сетевая папка может отвечать долго, поэтому слежение включаем из другого потока
        void Watch()
        {
            Unwatch();
            int my = watching; Zone z = Cur; string dir = cwd, where = z.Folder;
            Cond find = z.Find == null ? null : Cond.Of(z);
            aging.IsEnabled = find != null && find.Days > 0;
            if (find == null && dir == null) return;
            Task.Factory.StartNew(delegate
            {
                var made = new List<FileSystemWatcher>();
                var time = System.Diagnostics.Stopwatch.StartNew();
                if (find != null) foreach (string root in Finder.Roots(where)) WatchFind(z, find, root, made);
                else WatchFolder(dir, made);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (my != watching) { foreach (FileSystemWatcher w in made) w.Dispose(); return; }
                    watchers.AddRange(made);
                    if (made.Count > 0 && time.ElapsedMilliseconds > 300 && !refresh.IsEnabled) refresh.Start(); // пока включались, что-то могло измениться
                }));
            }, System.Threading.CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        void WatchFolder(string dir, List<FileSystemWatcher> made)
        {
            try
            {
                Finder.Reach(dir);
                var watcher = new FileSystemWatcher(dir);
                Action kick = delegate { Dispatcher.BeginInvoke(new Action(delegate { if (!refresh.IsEnabled) refresh.Start(); })); };
                watcher.Created += delegate { kick(); }; watcher.Deleted += delegate { kick(); };
                watcher.Renamed += delegate { kick(); }; watcher.Changed += delegate { kick(); };
                watcher.Error += delegate { kick(); }; // связь с сетевой папкой оборвалась
                watcher.EnableRaisingEvents = true;
                made.Add(watcher);
            }
            catch (DirectoryNotFoundException) { } // сообщение покажет сама полка
            catch (Exception ex) { App.Log(ex); }
        }

        void WatchFind(Zone z, Cond find, string dir, List<FileSystemWatcher> made)
        {
            int waiting = 0; // при потоке событий хватит одного напоминания
            Action again = delegate
            {
                if (System.Threading.Interlocked.Exchange(ref waiting, 1) == 1) return;
                Dispatcher.BeginInvoke(new Action(delegate { waiting = 0; if (Cur == z && !rescan.IsEnabled) rescan.Start(); }));
            };
            // важны подходящие имена и целые папки: внутри них тоже может быть искомое
            Func<string, bool> worth = p => find.Name(Path.GetFileName(p), false) || Path.GetExtension(p) == "" || Directory.Exists(p);
            try
            {
                Finder.Reach(dir);
                var w = new FileSystemWatcher(dir) { IncludeSubdirectories = true, InternalBufferSize = 65536, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                w.Created += delegate(object s, FileSystemEventArgs e) { if (worth(e.FullPath)) again(); };
                w.Deleted += delegate(object s, FileSystemEventArgs e) { if (worth(e.FullPath)) again(); };
                w.Changed += delegate(object s, FileSystemEventArgs e) { if (find.Name(Path.GetFileName(e.FullPath), false)) again(); };
                w.Renamed += delegate(object s, RenamedEventArgs e) { if (worth(e.FullPath) || worth(e.OldFullPath)) again(); };
                w.Error += delegate { again(); };
                w.EnableRaisingEvents = true;
                made.Add(w);
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) { App.Log(ex); }
        }

        string emptyText = "";

        // Диск читаем в фоне: недоступная сетевая папка не должна подвешивать окно
        public void Fill()
        {
            Fill(false);
        }

        string shownKey; // что нарисовано у поиска: без изменений не перерисовываем
        void Fill(bool soft)
        {
            int gen = ++generation;
            memo.Visibility = Cur.Note != null && !Collapsed2 && !Z.Bare ? Visibility.Visible : Visibility.Collapsed;
            if (Cur.Note != null) { FillNote(); return; }
            string dir = cwd, find = search.Text.Trim(), sort = Cur.Sort, where = Cur.Folder;
            Cond query = Cur.Find == null ? null : Cond.Of(Cur);
            string about = query == null ? null : query.Title(where);
            bool desc = Cur.Desc;
            List<string> items = Cur.Items.ToList();
            var usage = new Dictionary<string, int>(app.Cfg.Usage);
            var when = Collapsed2 ? DispatcherPriority.Background : DispatcherPriority.Normal; // сначала то, что на виду
            if ((query != null || dir != null) && tiles.Children.Count == 0 && !broken) { emptyText = query != null ? "Ищу…" : "Открываю папку…"; hint.Text = emptyText; }
            Task.Factory.StartNew(delegate
            {
                List<Entry> list = null;
                int total = 0; string key = null;
                var time = System.Diagnostics.Stopwatch.StartNew();
                if (query == null && dir == null && items.Any(p => Net.Remote(p) && !Net.Dead(p)))
                {
                    List<Entry> soon = items.Where(p => find == "" || Shell.Has(p, find)).Select(p => Net.Remote(p) ? Entry.Later(p) : new Entry(p)).ToList();
                    Order(soon, false, sort, desc, usage);
                    Dispatcher.BeginInvoke(new Action(delegate { if (gen == generation && tiles.Children.Count == 0) { emptyText = ""; Show(soon); } }));
                }
                try
                {
                    list = query == null ? Collect(dir, items, find, () => gen != generation)
                        : Finder.Scan(where, query, () => gen != generation).Where(q => find == "" || Shell.Has(q.Path, find)).ToList();
                    Order(list, query != null || dir != null, sort, desc, usage);
                    total = list.Count;
                    if (query != null && total > Finder.Shown) list = list.GetRange(0, Finder.Shown);
                    if (query != null) key = total + "|" + string.Join("|", list.Select(q => q.Path + q.Date.Ticks + " " + q.Size));
                }
                catch (DirectoryNotFoundException) { list = null; }
                catch (Exception ex) { App.Log(ex); list = null; }
                Dispatcher.BeginInvoke(when, new Action(delegate
                {
                    if (gen != generation) return;
                    if (query == null && dir != null) refresh.Interval = TimeSpan.FromMilliseconds(Math.Max(400, Math.Min(5000, time.ElapsedMilliseconds * 8)));
                    broken = list == null;
                    // большой диск не обходим чаще, чем успеваем
                    if (query != null) rescan.Interval = TimeSpan.FromMilliseconds(Math.Max(2500, time.ElapsedMilliseconds * 10));
                    if (broken) { rescan.Interval = TimeSpan.FromSeconds(30); rescan.Start(); } // появится сеть — папка откроется сама
                    if (soft && key != null && key == shownKey) return;
                    shownKey = key;
                    emptyText = list == null ? "Папка недоступна:\n" + (query != null ? where : dir) : list.Count > 0 ? ""
                        : query != null ? "Ничего не найдено:\n" + about : find != "" ? "Ничего не найдено"
                        : dir != null ? "Папка пуста" : "Перетащите сюда ярлыки, файлы или папки";
                    Show(list ?? new List<Entry>());
                    TextBlock name = names.FirstOrDefault(n => n.Tag == Cur);
                    if (query != null && name != null)
                        name.ToolTip = "Поиск: " + about + "\nНайдено: " + total + (total > Finder.Shown ? ", показаны первые " + Finder.Shown : "");
                }));
            });
        }
        static List<Entry> Collect(string dir, List<string> items, string find, Func<bool> stale)
        {
            Func<string, bool> match = p => find == "" || Shell.Has(p, find);
            if (dir == null) return items.Where(match).Select(p => new Entry(p)).ToList();
            Finder.Reach(dir);
            var found = new List<Entry>();
            var queue = new Queue<string>(); queue.Enqueue(dir);
            bool top = true;
            while (queue.Count > 0 && found.Count < 500 && !stale())
            {
                string d = queue.Dequeue();
                try
                {
                    foreach (string p in Directory.EnumerateFileSystemEntries(d))
                    {
                        if (Shell.Hidden(p)) continue;
                        if (match(p)) { found.Add(new Entry(p)); if (found.Count >= 500) break; }
                        // поиск заходит и во вложенные папки, кроме ссылок (они могут зацикливаться)
                        if (find != "" && Directory.Exists(p) && ((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0 || !Finder.IsLink(p))) queue.Enqueue(p);
                    }
                }
                catch (Exception) { if (top) throw; }
                top = false;
            }
            return found;
        }

        static void Order(List<Entry> l, bool folder, string sort, bool desc, Dictionary<string, int> usage)
        {
            if (sort == "manual" && !folder) return;
            Comparison<Entry> name = (a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Label, b.Label);
            Func<Entry, int> used = e => { int n; return usage.TryGetValue(e.Path, out n) ? n : 0; };
            Comparison<Entry> key = sort == "type" ? (a, b) => string.Compare(a.Type, b.Type, StringComparison.CurrentCulture)
                : sort == "size" ? (a, b) => a.Size.CompareTo(b.Size)
                : sort == "date" ? (a, b) => b.Date.CompareTo(a.Date)          // сначала новые
                : sort == "usage" ? (a, b) => used(b).CompareTo(used(a)) : name; // сначала частые
            l.Sort((a, b) =>
            {
                if (a.Dir != b.Dir && sort != "usage") return a.Dir ? -1 : 1;
                int r = key(a, b); if (desc) r = -r;
                return r != 0 ? r : name(a, b);
            });
        }

        // Готовый значок или строка полки. Если файл не изменился, при обновлении берётся как есть
        class Made
        {
            public Entry E; public Border Tile; public TextBlock Label;
            public Action<int> Mask; public Action Icon; public bool Loaded;
            public readonly List<TextBlock> Extra = new List<TextBlock>(); // дата, тип и размер

            public bool Same(Entry e) { return e.Dir == E.Dir && e.Found == E.Found && e.Label == E.Label; }

            public void Update(Entry e)
            {
                bool other = e.Date != E.Date || e.Size != E.Size;
                E.Date = e.Date; E.Size = e.Size;
                if (other && Extra.Count == 3) { Extra[0].Text = DateText(E); Extra[2].Text = E.SizeText; }
                if (other || !Loaded) Icon();
            }
        }
        Dictionary<string, Made> made = new Dictionary<string, Made>(StringComparer.OrdinalIgnoreCase);
        string madeKey; // вид, для которого они сделаны

        static string DateText(Entry e) { return e.Date == DateTime.MinValue ? "" : e.Date.ToString("dd.MM.yy HH:mm"); }

        void Show(List<Entry> list)
        {
            string key = string.Join("|", Cur.Id, Cur.View, Cur.IconSize, Cur.CellW, Cur.CellH, Z.Bare, Z.Tint, accent, light, Icons.Round);
            if (key != madeKey)
            {
                madeKey = key; made.Clear();
                tiles = Cur.View == 0 || Cur.View == 3 ? (Panel)new WrapPanel { Orientation = Z.Bare && Cur.View == 0 ? Orientation.Vertical : Orientation.Horizontal } : new StackPanel();
            }
            tiles.Margin = Z.Bare || Cell2 ? new Thickness(0) : new Thickness(8, 0, 10, 8);
            maskers.Clear(); labels.Clear();
            foreach (var c in cells) c.Clear();
            Heads(); FitCells();
            var now = new Dictionary<string, Made>(list.Count, StringComparer.OrdinalIgnoreCase);
            var want = new List<Border>(list.Count);
            foreach (Entry e in list)
            {
                Made m;
                if (now.ContainsKey(e.Path)) continue; // одинаковые пути показываем один раз
                if (!made.TryGetValue(e.Path, out m) || !m.Same(e)) m = Tile(e); else m.Update(e);
                now[e.Path] = m; want.Add(m.Tile);
                maskers.Add(m.Mask); labels[e.Path] = m.Label;
                for (int i = 0; i < m.Extra.Count; i++) cells[i].Add(m.Extra[i]);
            }
            made = now;
            Arrange(want);
            FitCols();
            if (scroll.Content != tiles) scroll.Content = tiles;
            PaintSelection(); ApplyHover();
        }

        // Приводит содержимое к нужному порядку, не трогая то, что уже на месте
        void Arrange(List<Border> want)
        {
            UIElementCollection has = tiles.Children;
            var keep = new HashSet<UIElement>(want);
            for (int i = has.Count - 1; i >= 0; i--) if (!keep.Contains(has[i])) has.RemoveAt(i);
            for (int i = 0; i < want.Count; i++)
            {
                if (i < has.Count && has[i] == want[i]) continue;
                if (want[i].Parent != null) has.Remove(want[i]);
                has.Insert(i, want[i]);
            }
        }

        // Список в колонки: колонки одинаковые и занимают всю ширину полки
        void FitCells()
        {
            var w = tiles as WrapPanel;
            if (w == null || Cur.View != 3) return;
            double room = Math.Max(120, (ActualWidth > 0 ? ActualWidth : Width) - 20);
            w.ItemWidth = Math.Floor(room / Math.Max(1, Math.Floor(room / 180)));
        }

        // ---- шапка таблицы: щелчок по названию сортирует, граница столбца тянется ----
        static readonly string[] HeadNames = { "Дата", "Тип", "Размер" }, HeadKeys = { "date", "type", "size" };
        const double MinCol = 36, MinName = 120;

        int[] Cols()
        {
            if (Cur.Cols == null || Cur.Cols.Length != 3 || Cur.Cols.Any(w => w < MinCol)) Cur.Cols = new[] { 92, 50, 60 };
            return Cur.Cols;
        }

        void ShowHeads() { heads.Visibility = Cur.View == 2 && !Z.Bare && !Collapsed2 ? Visibility.Visible : Visibility.Collapsed; }

        void Heads()
        {
            heads.Children.Clear(); ShowHeads();
            if (Cur.View != 2) return;
            for (int k = 2; k >= 0; k--)
            {
                int i = k;
                var g = new Grid(); DockPanel.SetDock(g, Dock.Right);
                TextBlock name = HeadName(HeadNames[i], HeadKeys[i], i == 2 ? TextAlignment.Right : TextAlignment.Left);
                g.Children.Add(name);
                // граница: тонкая черта, схватить можно чуть шире неё
                var line = new Border { Width = 1, Background = fg, Opacity = 0.25, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 5), IsHitTestVisible = false };
                var grip = new Border { Width = 7, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.SizeWE };
                double from = 0; int[] was = null; int left = -1; double free = 0;
                grip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    from = e.GetPosition(heads).X; was = (int[])Cols().Clone(); free = spare;
                    left = -1; for (int j = 0; j < i; j++) if (cells[j][0].IsVisible) left = j;
                    grip.CaptureMouse();
                };
                grip.MouseMove += delegate(object s, MouseEventArgs e) { if (grip.IsMouseCaptured) DragCol(i, left, was, e.GetPosition(heads).X - from, free); };
                grip.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; grip.ReleaseMouseCapture(); app.Save(); };
                g.Children.Add(line); g.Children.Add(grip);
                cells[i].Add(g); heads.Children.Add(g);
            }
            heads.Children.Add(HeadName("Имя", "name", TextAlignment.Left));
        }

        // dx — сдвиг границы вправо: столбец сужается, а расширяется сосед слева или имя
        void DragCol(int i, int left, int[] was, double dx, double free)
        {
            dx = Math.Min(dx, was[i] - MinCol);
            dx = Math.Max(dx, left >= 0 ? MinCol - was[left] : -free);
            int d = (int)Math.Round(dx);
            int[] w = Cols();
            w[i] = was[i] - d; if (left >= 0) w[left] = was[left] + d;
            FitCols();
        }

        TextBlock HeadName(string text, string key, TextAlignment al)
        {
            string sort = Cur.Sort == "manual" && Cur.Folder != null ? "name" : Cur.Sort;
            var b = new TextBlock { Foreground = fg, Opacity = 0.65, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextAlignment = al, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 4, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Сортировать" };
            b.Inlines.Add(new System.Windows.Documents.Run(text));
            if (sort == key) // стрелка: вверх — по возрастанию; даты по умолчанию идут от новых к старым
                b.Inlines.Add(new System.Windows.Documents.Run("  " + (Cur.Desc != (key == "date") ? "\uE70D" : "\uE70E")) { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 8 });
            b.MouseEnter += delegate { b.Opacity = 1; }; b.MouseLeave += delegate { b.Opacity = 0.65; };
            b.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; SortBy(key); };
            return b;
        }

        void SortBy(string key)
        {
            string sort = Cur.Sort == "manual" && Cur.Folder != null ? "name" : Cur.Sort;
            Cur.Desc = sort == key && !Cur.Desc; Cur.Sort = key;
            Refilled();
        }

        // На узкой полке столбцы уступают место имени: первым пропадает тип, потом размер, потом дата
        void FitCols()
        {
            if (Cur.View != 2) return;
            int[] w = Cols();
            double room = (ActualWidth > 0 ? ActualWidth : Width) - 20 - MinName;
            foreach (int i in new[] { 0, 2, 1 })
            {
                bool on = room >= w[i] + 10;
                if (on) room -= w[i] + 10; else room = -1;
                foreach (FrameworkElement c in cells[i])
                {
                    c.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                    c.Width = c is Grid ? w[i] + 10 : w[i]; // у ячеек поля снаружи, у шапки внутри
                }
            }
            spare = Math.Max(0, room);
        }
        TextBlock Cell(string t, double w, TextAlignment al)
        {
            var b = new TextBlock { Text = t, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, TextAlignment = al, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 4, 0) };
            if (w > 0) { b.Width = w; b.Opacity = 0.7; DockPanel.SetDock(b, Dock.Right); }
            return b;
        }

        bool Cell2 { get { return Cur.View == 0 && Cur.CellW > 0 && Cur.CellH > 0; } }

        Made Tile(Entry en)
        {
            var made1 = new Made { E = en };
            string path = en.Path;
            bool icons = Cur.View == 0;
            bool wideCell = Cur.View == 3;
            int size = icons ? Cur.IconSize : wideCell ? 32 : 20;
            List<TextBlock> extra = made1.Extra;
            var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            // заглушка, которую вместо значка показывает приватный режим
            var cover = new Border { Width = size * 0.8, Height = size * 0.8, CornerRadius = new CornerRadius(size * 0.2), Background = fg, Opacity = 0.25, Visibility = Visibility.Hidden };
            // Мышь ловят только картинка и подпись; с промежутков между ними начинается рамка выделения
            Brush touch = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            var pic = new Grid { Background = touch, HorizontalAlignment = HorizontalAlignment.Center }; pic.Children.Add(cover); pic.Children.Add(img);
            TextBlock label;
            var tile = new Border { CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Tag = path };
            Border hot = tile;
            if (icons)
            {
                bool cell = Cell2;
                pic.Margin = new Thickness(0, cell ? 2 : 6, 0, 4);
                var sp = new StackPanel(); sp.Children.Add(pic);
                var name = new TextBlock
                {
                    Text = en.Label, Foreground = fg, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.WrapWithOverflow,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 33, FontSize = cell ? 12 : 11.5, Margin = new Thickness(cell ? 1 : 3, 0, cell ? 1 : 3, 0)
                };
                if (cell) // длинное слово обрезаем в строке, как в проводнике, а не переносим по дефису
                {
                    name.Text = en.Label.Replace('-', '\u2011');
                    TextOptions.SetTextFormattingMode(name, TextFormattingMode.Display);
                }
                // подпись лежит прямо на обоях, тень сохраняет её читаемой
                if (Z.Bare) name.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Opacity = 0.9 };
                name.HorizontalAlignment = HorizontalAlignment.Center; name.Background = touch;
                sp.Children.Add(name); label = name;
                // подсветка — отдельная подложка; на рабочем столе она сама часть значка
                var both = new Grid(); both.Children.Add(new Border { CornerRadius = new CornerRadius(6), IsHitTestVisible = Z.Bare }); both.Children.Add(sp);
                tile.Width = cell ? Cur.CellW : size + 40; tile.Height = cell ? Cur.CellH : size + 48;
                hot = new Border { Child = both, MinWidth = Math.Min(size + 6, tile.Width), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
                tile.Background = null; tile.Child = hot;
            }
            else
            {
                var d = new DockPanel { Height = wideCell ? 42 : 26 };
                pic.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(pic, Dock.Left);
                if (Cur.View == 2)
                {
                    int[] w = Cols();
                    extra.Add(Cell(DateText(en), w[0], TextAlignment.Left));
                    extra.Add(Cell(en.Type, w[1], TextAlignment.Left));
                    extra.Add(Cell(en.SizeText, w[2], TextAlignment.Right));
                    for (int i = 2; i >= 0; i--) d.Children.Add(extra[i]);
                }                label = Cell(en.Label, 0, TextAlignment.Left);
                if (wideCell) { label.TextWrapping = TextWrapping.Wrap; label.MaxHeight = 33; }
                var left = new DockPanel(); left.Children.Add(pic); left.Children.Add(label);
                hot = new Border { Child = left, Background = touch, HorizontalAlignment = HorizontalAlignment.Left };
                d.Children.Add(hot);
                tile.Child = d;
            }
            made1.Tile = tile; made1.Label = label;
            made1.Mask = delegate(int m)
            {
                label.Opacity = (m & 1) != 0 ? 0 : 1;
                foreach (TextBlock x in extra) x.Opacity = (m & 1) != 0 ? 0 : 0.7;
                img.Visibility = (m & 2) != 0 ? Visibility.Hidden : Visibility.Visible;
                cover.Visibility = (m & 2) != 0 ? Visibility.Visible : Visibility.Hidden;
                ToolTipService.SetIsEnabled(tile, m == 0); // подсказка тоже выдала бы имя
            };
            tile.ToolTip = !en.Found ? "Не найдено: " + path : Shell.IsVirtual(path) ? en.Label : path;
            if (!en.Found) tile.Child.Opacity = 0.4;
            int px = (int)Math.Round(size * App.Scale), tint = Z.Tint == 0 ? -1 : Z.Tint == 1 ? 0xFFFFFF : Mix(accent, 0xFFFFFF, 0.25);
            made1.Icon = delegate { Icons.Load(path, px, tint, delegate(BitmapSource b) { img.Source = b; made1.Loaded = true; }); };
            made1.Icon();

            Point? down = null;
            Border wide = icons ? hot : tile; // в списке подсветка и меню работают по всей строке
            wide.MouseEnter += delegate { Paint(tile, true); };
            wide.MouseLeave += delegate { Paint(tile, false); };
            hot.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (e.ClickCount == 2)
                {
                    down = null;
                    if (!app.Cfg.SingleClick) OpenTile(en);
                    return;
                }
                down = e.GetPosition(this);
                Activate();
                app.Unselect(this);
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) { PickRange(path); PaintSelection(); return; }
                anchor = path;
                if (Keyboard.Modifiers == ModifierKeys.Control) { if (!selected.Remove(path)) selected.Add(path); }
                else if (!selected.Contains(path)) { selected.Clear(); selected.Add(path); }
                PaintSelection();
            };
            hot.MouseLeftButtonUp += delegate
            {
                if (down != null && app.Cfg.SingleClick && Keyboard.Modifiers == ModifierKeys.None) { down = null; OpenTile(en); return; }
                if (down != null && Keyboard.Modifiers == ModifierKeys.None && selected.Count > 1) { selected.Clear(); selected.Add(path); PaintSelection(); }
                down = null;
            };
            hot.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (down == null || e.LeftButton != MouseButtonState.Pressed) return;
                Vector d = e.GetPosition(this) - down.Value;
                if (Math.Abs(d.X) < 5 && Math.Abs(d.Y) < 5) return;
                down = null;
                string[] all = selected.Contains(path) ? tiles.Children.Cast<FrameworkElement>().Select(t => (string)t.Tag).Where(selected.Contains).ToArray() : new[] { path };
                string[] real = all.Where(p => !Shell.IsVirtual(p)).ToArray();
                var data = new DataObject();
                data.SetData(DragFormat, Cur.Id + "|" + string.Join("|", all));
                if (real.Length > 0) data.SetData(DataFormats.FileDrop, real);
                // Над пустым рабочим столом бросок забираем себе: проводник стал бы копировать файл в ту же папку
                bool mine = Cur.Folder == null, toDesk = false;
                Zone from = Cur;
                QueryContinueDragEventHandler ask = delegate(object o, QueryContinueDragEventArgs a)
                {
                    if (!mine || a.EscapePressed || (a.KeyStates & DragDropKeyStates.LeftMouseButton) != 0 || !DesktopMouse.UnderCursor()) return;
                    toDesk = true; a.Action = DragAction.Cancel; a.Handled = true;
                };
                GiveFeedbackEventHandler look = delegate(object o, GiveFeedbackEventArgs a)
                {
                    if (!mine || !DesktopMouse.UnderCursor()) return;
                    Mouse.SetCursor(Cursors.Hand); a.UseDefaultCursors = false; a.Handled = true;
                };
                DragDrop.AddQueryContinueDragHandler(tile, ask); DragDrop.AddGiveFeedbackHandler(tile, look);
                if (mine) { app.DragFiles = all; app.DragFrom = from; }
                try { DragDrop.DoDragDrop(tile, data, DragDropEffects.Copy | DragDropEffects.Link); } // без Move: исходный файл не исчезнет
                finally { app.DragFiles = null; app.DragFrom = null; DragDrop.RemoveQueryContinueDragHandler(tile, ask); DragDrop.RemoveGiveFeedbackHandler(tile, look); }
                if (toDesk) { Native.POINT at; Native.GetCursorPos(out at); app.DropOnDesktop(all, at, from); }
            };
            wide.MouseRightButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; ItemMenu(path); };
            return made1;
        }

        void OpenTile(Entry en)
        {
            if (en.Dir && cwd != null && app.Cfg.PortalNav && Keyboard.Modifiers != ModifierKeys.Control) Go(en.Path); else Launch(en.Path, false);
        }

        void Launch(string path, bool admin) { app.Used(path); app.EndPeek(); Shell.Open(path, admin); }

        void Paint(Border tile, bool over)
        {
            var box = tile.Child as Border;
            Border plate = box == null ? tile : (Border)((Grid)box.Child).Children[0];
            if (selected.Contains((string)tile.Tag))
            {
                Color c = SystemParameters.WindowGlassColor; c.A = (byte)(over ? 150 : 115); // цвет выделения Windows
                plate.Background = new SolidColorBrush(c);
            }
            else if (over) plate.Background = new SolidColorBrush(light ? Color.FromArgb(35, 0, 0, 0) : Color.FromArgb(35, 255, 255, 255));
            else plate.Background = null; // пустое место пропускает мышь дальше
        }
        // Место в сетке свободных значков под точкой экрана
        public int IndexAt(double x, double y)
        {
            double cw = Cell2 ? Cur.CellW : Cur.IconSize + 40, ch = Cell2 ? Cur.CellH : Cur.IconSize + 48;
            int rows = Math.Max(1, (int)(ActualHeight / ch));
            int col = Math.Max(0, (int)((x - Left) / cw)), row1 = Math.Max(0, Math.Min(rows - 1, (int)((y - Top) / ch)));
            return Math.Min(Cur.Items.Count, col * rows + row1);
        }

        // ---- выделение ----
        public IntPtr Handle2 { get { return handle; } }
        public int SelectedCount { get { return selected.Count; } }
        public void SelectAll() { foreach (Border t in tiles.Children) selected.Add((string)t.Tag); PaintSelection(); }
        public void Unselect() { if (selected.Count > 0) { selected.Clear(); PaintSelection(); } }

        // add — добавить к уже выделенному (с Ctrl)
        public void StartPick(bool add)
        {
            if (!add) selected.Clear();
            pickBase = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
            PaintSelection();
        }

        // Выделяет всё, чего касается рамка; координаты считаются от элемента rel
        public void Pick(Rect r, Visual rel)
        {
            selected.Clear();
            foreach (Border t in tiles.Children)
            {
                Border b = t.Child as Border ?? t;
                if (pickBase.Contains((string)t.Tag) || r.IntersectsWith(b.TransformToAncestor(rel).TransformBounds(new Rect(b.RenderSize)))) selected.Add((string)t.Tag);
            }
            PaintSelection();
        }

        void PickRange(string to)
        {
            List<string> all = tiles.Children.Cast<Border>().Select(t => (string)t.Tag).ToList();
            int a = Math.Max(0, all.FindIndex(p => Shell.Same(p, anchor))), b = all.FindIndex(p => Shell.Same(p, to));
            selected.Clear();
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) selected.Add(all[i]);
        }

        void PaintSelection() { foreach (Border t in tiles.Children) Paint(t, t.IsMouseOver); }

        void OnKey(object s, KeyEventArgs e)
        {
            if (editing || search.IsKeyboardFocusWithin || memo.IsKeyboardFocused) return;
            if (e.Key == Key.Enter) foreach (string p in selected.ToList()) Launch(p, false);
            else if (e.Key == Key.Delete && Cur.Holds()) foreach (string p in selected.ToList()) app.RemoveItem(Cur, p);
            else if (e.Key == Key.F2)
            {
                if (selected.Count == 1 && !Shell.IsVirtual(selected.First())) RenameInline(selected.First()); else if (!Z.Bare) BeginRename();
            }
            else if (e.Key == Key.F5) app.RefreshIcons();
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) ToggleSearch();
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) app.Undo();
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SelectAll();
            }
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Z.Bare) app.PasteToDesktop();
            else if (e.Key == Key.Escape) Unselect();
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                var files = new System.Collections.Specialized.StringCollection();
                files.AddRange(selected.Where(p => !Shell.IsVirtual(p)).ToArray());
                if (files.Count > 0) Clipboard.SetFileDropList(files);
            }
            else if (e.Key == Key.Back && back.IsVisible) Go(Path.GetDirectoryName(cwd));
        }

        void ToggleSearch()
        {
            bool on = search.Visibility != Visibility.Visible;
            search.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) { search.Text = ""; return; }
            if (Z.Rolled) { expanded = true; Place(); }
            Activate();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { search.Focus(); }));
        }

        // ---- перетаскивание ----
        static string[] Own(DragEventArgs e) { return ((string)e.Data.GetData(DragFormat)).Split('|'); }

        void OnZoneDragOver(object s, DragEventArgs e)
        {
            e.Handled = true; e.Effects = DragDropEffects.None;
            bool own = e.Data.GetDataPresent(DragFormat), files = e.Data.GetDataPresent(DataFormats.FileDrop);
            if (!own && !files || Cur.Find != null || Cur.Note != null) return; // в результаты поиска и в заметку файл положить нельзя
            if (Cur.Folder != null)
            {
                if (!files || own && Own(e)[0] == Cur.Id) return;
                bool move = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0 && (e.AllowedEffects & DragDropEffects.Move) != 0;
                e.Effects = move ? DragDropEffects.Move : DragDropEffects.Copy & e.AllowedEffects;
            }
            else e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy & e.AllowedEffects;
        }

        void OnZoneDrop(object s, DragEventArgs e)
        {
            OnZoneDragOver(s, e);
            if (e.Effects == DragDropEffects.None) return;
            var files = e.Data.GetDataPresent(DataFormats.FileDrop) ? (string[])e.Data.GetData(DataFormats.FileDrop) : new string[0];
            if (Cur.Folder != null)
            {
                bool move = e.Effects == DragDropEffects.Move;
                string dir = cwd;
                e.Effects = DragDropEffects.None; // перемещаем сами: источник ничего удалять не должен
                Dispatcher.BeginInvoke(new Action(delegate { Transfer(files, dir, move); }));
                return;
            }
            string from = null;
            if (e.Data.GetDataPresent(DragFormat)) { string[] v = Own(e); from = v[0]; files = v.Skip(1).ToArray(); }
            int at = Cur.Items.Count;
            foreach (FrameworkElement t in tiles.Children)
            {
                Point p = e.GetPosition(t);
                bool before = Z.Bare ? p.X >= 0 && p.X < t.ActualWidth && p.Y < t.ActualHeight / 2 : Cur.View == 0 || Cur.View == 3 ? p.Y >= 0 && p.Y < t.ActualHeight && p.X < t.ActualWidth / 2 : p.Y < t.ActualHeight / 2;
                if (!before) continue;
                at = Math.Max(0, Cur.Items.FindIndex(i => Shell.Same(i, (string)t.Tag)));
                break;
            }
            app.AddItems(Cur, files, at, from);
        }

        public static void Transfer(string[] files, string dir, bool move)
        {
            var ui = VB.FileIO.UIOption.AllDialogs;
            foreach (string f in files)
            {
                try
                {
                    string dst = Path.Combine(dir, Path.GetFileName(f));
                    if (Shell.Same(dst, f)) continue;
                    if (Directory.Exists(f)) { if (move) VB.FileIO.FileSystem.MoveDirectory(f, dst, ui); else VB.FileIO.FileSystem.CopyDirectory(f, dst, ui); }
                    else if (move) VB.FileIO.FileSystem.MoveFile(f, dst, ui); else VB.FileIO.FileSystem.CopyFile(f, dst, ui);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Полки"); }
            }
        }

        // ---- заметка ----
        const char Todo = '\u2610', Done = '\u2611'; // пустой и отмеченный квадратики

        void SetupNote()
        {
            memo.AcceptsReturn = true; memo.TextWrapping = TextWrapping.Wrap; memo.Background = Brushes.Transparent; memo.BorderThickness = new Thickness(0);
            memo.Padding = new Thickness(10, 2, 10, 8); memo.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; memo.Visibility = Visibility.Collapsed; memo.ContextMenu = null;
            memo.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), App.ScrollStyle);
            memo.TextChanged += delegate
            {
                if (memoLoading || Cur.Note == null) return;
                Cur.Note = memo.Text; app.Save();
                hint.Text = emptyText = memo.Text == "" ? "Щёлкните и пишите" : "";
            };
            memo.GotKeyboardFocus += delegate { Hovered(); }; memo.LostKeyboardFocus += delegate { Hovered(); };
            memo.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                int i = memo.GetCharacterIndexFromPoint(e.GetPosition(memo), false);
                if (i < 0 || !Flip(i)) return;
                e.Handled = true;
            };
            memo.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { e.Handled = true; Keyboard.ClearFocus(); Focus(); Hovered(); }
                else if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ToggleTask(); }
                else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) e.Handled = NextTask();
            };
            memo.MouseRightButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                var m = new ContextMenu(); bool some = memo.SelectionLength > 0;
                Add(m, "Дело с галочкой (Ctrl+T)", ToggleTask);
                m.Items.Add(new Separator());
                Add(m, "Отменить правку", delegate { memo.Undo(); }).IsEnabled = memo.CanUndo;
                Add(m, "Вырезать", memo.Cut).IsEnabled = some; Add(m, "Копировать", memo.Copy).IsEnabled = some;
                Add(m, "Вставить", memo.Paste); Add(m, "Выделить всё", memo.SelectAll);
                m.Items.Add(new Separator());
                Add(m, "Меню заметки…", ShowMenu);
                Popup(m);
            };
        }

        void FillNote()
        {
            broken = false; emptyText = Cur.Note == "" ? "Щёлкните и пишите" : "";
            Show(new List<Entry>());
            memo.FontSize = Math.Max(9, Cur.NoteSize); memo.FontFamily = new FontFamily("Segoe UI, Segoe UI Symbol"); // второй шрифт — для квадратиков, иначе они разного размера
            memo.Foreground = memo.CaretBrush = fg;
            maskers.Add(delegate(int m) { memo.Opacity = (m & 1) != 0 ? 0 : 1; });
            if (memo.Text != Cur.Note)
            {
                memoLoading = true; memo.IsUndoEnabled = false; memo.Text = Cur.Note; memo.IsUndoEnabled = true; memoLoading = false;
            }
            ApplyHover();
        }

        public void EditNote()
        {
            if (Z.Rolled && !expanded) Expand(true);
            Activate();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { memo.Focus(); memo.CaretIndex = memo.Text.Length; }));
        }

        void Put(int at, int length, string text)
        {
            int c = memo.CaretIndex;
            memo.Select(at, length); memo.SelectedText = text;
            memo.Select(Math.Max(0, Math.Min(memo.Text.Length, c > at ? c + text.Length - length : c)), 0);
        }

        // Щелчок по квадратику отмечает дело сделанным или снимает отметку
        bool Flip(int i)
        {
            if (i >= memo.Text.Length || memo.Text[i] != Todo && memo.Text[i] != Done) return false;
            Put(i, 1, (memo.Text[i] == Todo ? Done : Todo).ToString());
            return true;
        }

        int LineStart(int i) { return i <= 0 ? 0 : memo.Text.LastIndexOf('\n', i - 1) + 1; }
        bool IsTask(int start) { return start < memo.Text.Length && (memo.Text[start] == Todo || memo.Text[start] == Done); }

        // Выделенные строки становятся делами, а если уже дела — снова обычным текстом
        void ToggleTask()
        {
            int from = LineStart(memo.SelectionStart), at = LineStart(memo.SelectionStart + memo.SelectionLength);
            bool off = IsTask(from);
            while (true)
            {
                if (off) { if (IsTask(at)) Put(at, at + 1 < memo.Text.Length && memo.Text[at + 1] == ' ' ? 2 : 1, ""); }
                else if (!IsTask(at)) Put(at, 0, Todo + " ");
                if (at <= from) break;
                at = LineStart(at - 1);
            }
            memo.Focus();
        }

        // Enter в строке с делом начинает следующее, на пустом деле — заканчивает список
        bool NextTask()
        {
            int start = LineStart(memo.CaretIndex);
            if (!IsTask(start) || memo.CaretIndex <= start) return false;
            int end = memo.Text.IndexOf('\n', start); if (end < 0) end = memo.Text.Length;
            if (memo.Text.Substring(start + 1, end - start - 1).Trim() == "") { Put(start, Math.Min(2, end - start), ""); return true; }
            memo.SelectedText = Environment.NewLine + Todo + " ";
            memo.CaretIndex = memo.SelectionStart + memo.SelectionLength;
            return true;
        }

        // ---- меню ----
        static MenuItem Add(ItemsControl m, string text, Action act, bool check = false)
        {
            var i = new MenuItem { Header = text.Replace("_", "__"), IsChecked = check };
            if (act != null) i.Click += delegate { act(); };
            m.Items.Add(i);
            return i;
        }

        void Popup(ContextMenu m) { Modal(delegate { NativeMenu.Show(handle, m); }); }

        // Меню открываем после обработки щелчка; пока оно открыто, полка не сворачивается
        void Modal(Action show)
        {
            menuOpen = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                try { show(); } finally { menuOpen = false; Hovered(); }
            }));
        }

        void ItemMenu(string path)
        {
            if (!selected.Contains(path)) { selected.Clear(); selected.Add(path); PaintSelection(); }
            string[] all = selected.ToArray();
            var m = new ContextMenu();
            MenuItem own = Add(m, "Полки", null);
            if (!Shell.IsVirtual(path) && all.Length == 1) Add(own, "Показать в проводнике", delegate { Shell.Reveal(path); });
            if (Cur.Folder == null)
            {
                MenuItem to = Add(own, "Перенести на полку", null);
                foreach (Zone q in app.Cfg.Zones.Where(x => x.Holds() && x != Cur))
                { Zone t = q; Add(to, t.Title, delegate { app.AddItems(t, all, t.Items.Count, Cur.Id); }); }
                to.IsEnabled = to.Items.Count > 0;
                Add(own, "Убрать с полки (файл останется)", delegate { foreach (string p in all) app.RemoveItem(Cur, p); });
            }
            if (Z.Bare) { own.Items.Add(new Separator()); Add(own, "Меню этих значков…", ShowMenu); }
            if (own.Items.Count == 0) m.Items.Clear();
            Modal(delegate
            {
                ShellMenu.Show(handle, all, m, delegate(string verb)
                {
                    if (verb == "rename") { RenameInline(path); return true; }
                    if (verb == "open") { foreach (string p in all) Launch(p, false); return true; } // учитываем частоту запуска
                    app.EndPeek();
                    return false;
                });
            });
        }

        // Правка имени прямо под значком
        void RenameInline(string path)
        {
            TextBlock label;
            if (Shell.IsVirtual(path) || !labels.TryGetValue(path, out label)) return;
            var panel = label.Parent as Panel;
            if (panel == null) return;
            string full = Path.GetFileName(path), shown = Shell.Label(path), tail = full.StartsWith(shown) ? full.Substring(shown.Length) : "";
            var box = new TextBox { Text = shown, FontSize = 12, Padding = new Thickness(1), TextWrapping = TextWrapping.Wrap, MaxHeight = 60, MinWidth = 40, TextAlignment = Cur.View == 0 ? TextAlignment.Center : TextAlignment.Left };
            panel.Children.Insert(panel.Children.IndexOf(label) + 1, box);
            label.Visibility = Visibility.Collapsed; editing = true;
            bool done = false;
            Action<bool> end = delegate(bool ok)
            {
                if (done) return;
                done = true; editing = false;
                panel.Children.Remove(box); label.Visibility = Visibility.Visible;
                string n = box.Text.Trim();
                if (ok && n != "" && n != shown) RenameFile(path, n + tail);
                Hovered();
            };
            box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { e.Handled = true; end(true); } else if (e.Key == Key.Escape) { e.Handled = true; end(false); }
            };
            box.LostKeyboardFocus += delegate { end(true); };
            Activate();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { box.Focus(); box.SelectAll(); }));
        }

        static void RenameFile(string path, string n)
        {
            try
            {
                if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException("В имени есть недопустимые знаки.");
                string dst = Path.Combine(Path.GetDirectoryName(path), n);
                if (Directory.Exists(path)) Directory.Move(path, dst); else File.Move(path, dst);
                ((App)Application.Current).Renamed(path, dst);
            }
            catch (Exception ex) { MessageBox.Show("Не удалось переименовать.\n" + ex.Message, "Полки"); }
        }

        void Changed() { Look(); app.Save(); }
        void Refilled() { Look(); Fill(); app.Save(); }
        void Refind() { Show(new List<Entry>()); Watch(); Refilled(); }

        void ShowMenu()
        {
            var m = new ContextMenu();
            Zone z = Cur;
            Add(m, "Переименовать", BeginRename);
            Add(m, Z.Rolled ? "Развернуть" : "Свернуть в заголовок", ToggleRoll);
            if (z.Note == null) Add(m, "Поиск", ToggleSearch);
            if (app.UndoName != null) Add(m, "Отменить: " + app.UndoName, app.Undo);
            if (z.Find != null)
            {
                Add(m, "Условия поиска…", delegate
                {
                    new FindWindow(Cond.Of(z), z.Folder, false, delegate(Cond c, string where, string title)
                    {
                        app.Step("условия поиска");
                        if (z.Title == Cond.Of(z).Title(z.Folder) || z.Title == z.Find || z.Title == "") z.Title = title; // своё название не трогаем
                        z.Find = c.Text; z.Kind = c.Kind; z.Days = c.Days; z.MinMB = c.MinMB; z.Folder = where;
                        if (Cur == z) Refind(); else app.Save();
                    }).Show();
                });
            }

            if (z.Note != null)
            {
                Add(m, "Дело с галочкой (Ctrl+T)", ToggleTask);
                MenuItem ts = Add(m, "Размер текста", null);
                foreach (int q in new[] { 12, 14, 17, 20, 26 }) { int n = q; Add(ts, n.ToString(), delegate { z.NoteSize = n; Refilled(); }, z.NoteSize == n); }
            }

            MenuItem v = Add(m, "Вид", null);
            foreach (var kv in new[] { Tuple.Create("Значки", 0), Tuple.Create("Список", 1), Tuple.Create("Список в несколько колонок", 3), Tuple.Create("Таблица", 2) })
            { int n = kv.Item2; Add(v, kv.Item1, delegate { z.View = n; Refilled(); }, z.View == n); }            v.Items.Add(new Separator());
            foreach (var kv in new[] { Tuple.Create("Мелкие значки", 32), Tuple.Create("Средние значки", 40), Tuple.Create("Крупные значки", 56), Tuple.Create("Огромные значки", 80) })
            { int n = kv.Item2; Add(v, kv.Item1, delegate { z.IconSize = n; z.CellW = z.CellH = 0; Refilled(); }, z.IconSize == n); }
            v.Items.Add(new Separator());
            MenuItem sp = Add(v, "Расстояние между значками", null);
            foreach (var kv in new[] { Tuple.Create("Плотно", 20, 42), Tuple.Create("Обычно", 0, 0), Tuple.Create("Просторно", 64, 66) })
            {
                int cw = kv.Item2 == 0 ? 0 : z.IconSize + kv.Item2, ch = kv.Item3 == 0 ? 0 : z.IconSize + kv.Item3;
                Add(sp, kv.Item1, delegate { z.CellW = cw; z.CellH = ch; Refilled(); }, z.CellW == cw && z.CellH == ch);
            }
            Add(v, "Обновить значки (F5)", app.RefreshIcons);
            Add(v, "Свободные значки (без рамки и заголовка)", delegate { Z.Bare = !Z.Bare; Place(); Refilled(); app.WatchMouse(); }, Z.Bare);

            MenuItem o = Add(m, "Сортировка", null);
            foreach (var kv in new[] { Tuple.Create("Вручную", "manual"), Tuple.Create("По имени", "name"), Tuple.Create("По типу", "type"),
                Tuple.Create("По размеру", "size"), Tuple.Create("По дате", "date"), Tuple.Create("По частоте запуска", "usage") })
            {
                string n = kv.Item2;
                if (n == "manual" && z.Folder != null) continue;
                Add(o, kv.Item1, delegate { z.Sort = n; Refilled(); }, z.Sort == n || z.Folder != null && z.Sort == "manual" && n == "name");
            }
            o.Items.Add(new Separator());
            Add(o, "В обратном порядке", delegate { z.Desc = !z.Desc; Refilled(); }, z.Desc);

            if (z.Note != null) { m.Items.Remove(v); m.Items.Remove(o); }
            LookMenu(Add(m, "Оформление", null));

            MenuItem b = Add(m, "Поведение", null);
            Add(b, "Закрепить эту полку", delegate { Z.Locked = !Z.Locked; app.Save(); }, Z.Locked);
            Add(b, "Приватная полка (скрывать содержимое)", delegate { Z.Private = !Z.Private; Changed(); }, Z.Private);
            Add(b, "Без курсора показывать только название", delegate { Z.Clean = !Z.Clean; Changed(); }, Z.Clean);
            Add(b, "Бледнеть без курсора", delegate { Z.Dim = !Z.Dim; Changed(); }, Z.Dim);
            Add(b, "Показывать заголовок только при наведении", delegate { Z.TitleHover = !Z.TitleHover; Changed(); }, Z.TitleHover);
            Add(b, "Не прятать при быстром скрытии", delegate { Z.KeepVisible = !Z.KeepVisible; app.Save(); }, Z.KeepVisible);

            MenuItem t = Add(m, "Вкладки", null);
            Add(t, "Новая вкладка", delegate { app.NewTab(this); });
            MenuItem j = Add(t, "Присоединить к полке", null);
            foreach (Zone q in app.Cfg.Zones.Where(x => x.Host == null && x != Z)) { Zone h = q; Add(j, h.Title, delegate { app.Merge(Z, h); }); }
            j.IsEnabled = j.Items.Count > 0;
            Add(t, "Отделить эту вкладку", delegate { app.Split(this); }).IsEnabled = app.TabsOf(Z).Count > 1;

            MenuItem pg = Add(m, "Страница", null);
            for (int i = 1; i <= app.Cfg.Pages; i++) { int n = i; Add(pg, "Страница " + n, delegate { Z.Page = n; Z.AllPages = false; app.Save(); app.ApplyVisibility(); }, !Z.AllPages && Z.Page == n); }
            Add(pg, "На всех страницах", delegate { Z.AllPages = !Z.AllPages; if (!Z.AllPages) Z.Page = app.Cfg.Page; app.Save(); }, Z.AllPages);
            if (app.Cfg.Pages < 9) Add(pg, "На новую страницу", delegate { app.Cfg.Pages++; Z.Page = app.Cfg.Pages; Z.AllPages = false; app.GoPage(Z.Page); });

            if (app.DeskList.Count > 1)
            {
                MenuItem vd = Add(m, "Виртуальный стол", null);
                Add(vd, "На всех столах", delegate { app.ToDesk(Z, null); }, Z.Desk == null);
                foreach (Desks.Desk q in app.DeskList) { Desks.Desk to = q; Add(vd, "Только «" + q.Name + "»" + (q.Id == app.Desk ? " (этот)" : ""), delegate { app.ToDesk(Z, to); }, Z.Desk == q.Id); }
            }

            if (cwd != null) Add(m, "Открыть папку", delegate { Shell.Open(cwd, false); });
            m.Items.Add(new Separator());
            Add(m, "Новая полка", delegate { app.NewZone(null); });
            Add(m, "Новая полка из папки…", app.NewFolderZone);
            Add(m, "Новая полка-поиск…", app.NewFindZone);
            Add(m, "Новая заметка", app.NewNote);
            m.Items.Add(new Separator());
            Add(m, "Удалить «" + z.Title + "»…", delegate
            {
                if (MessageBox.Show(z.Note != null ? "Удалить заметку «" + z.Title + "» вместе с текстом?\nВернуть её можно сразу по Ctrl+Z." : "Удалить полку «" + z.Title + "»?\nСами файлы останутся на месте.", "Полки",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) app.DeleteZone(z);
            });
            Popup(m);
        }

        void LookMenu(MenuItem m)
        {
            MenuItem c = Add(m, "Цвет", null);
            for (int i = 0; i < ColorNames.Length; i++) { int n = i; Add(c, ColorNames[i], delegate { Z.Color = n; Refilled(); }, Z.Color == n); }
            c.Items.Add(new Separator());
            Add(c, "Подобрать по обоям", delegate { Z.Color = -2; Refilled(); }, Z.Color == -2);
            Add(c, "Свой цвет…", delegate
            {
                using (var d = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(255, System.Drawing.Color.FromArgb(Z.Custom)) })
                    if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) { Z.Custom = d.Color.ToArgb() & 0xFFFFFF; Z.Color = -1; Refilled(); }
            }, Z.Color == -1);
            MenuItem o = Add(m, "Непрозрачность", null);
            foreach (int x in new[] { 1, 20, 35, 55, 75, 90, 100 }) { int n = x; Add(o, n == 1 ? "Прозрачный фон" : n + " %", delegate { Z.Opacity = n; Changed(); }, Z.Opacity == n); }
            Add(m, "Живое размытие (и под живыми обоями)", delegate { Z.Blur = !Z.Blur; if (Z.Blur) { Z.Matte = false; if (Z.Opacity > 55) Z.Opacity = 55; } Changed(); }, Z.Blur);
            Add(m, "Матовый фон из обоев (неподвижный)", delegate { Z.Matte = !Z.Matte; if (Z.Matte) Z.Blur = false; Changed(); }, Z.Matte);
            Add(m, "Рамка", delegate { Z.Outline = !Z.Outline; Changed(); }, Z.Outline);
            MenuItem k = Add(m, "Углы", null);
            foreach (var kv in new[] { Tuple.Create("Прямые", 0), Tuple.Create("Скруглённые", 10), Tuple.Create("Круглые", 18) }) { int n = kv.Item2; Add(k, kv.Item1, delegate { Z.Corner = n; Changed(); }, Z.Corner == n); }
            MenuItem i2 = Add(m, "Окраска значков", null);
            string[] tints = { "Обычная", "Чёрно-белая", "В цвет полки" };
            for (int i = 0; i < 3; i++) { int n = i; Add(i2, tints[i], delegate { Z.Tint = n; Refilled(); }, Z.Tint == n); }
            MenuItem tl = Add(m, "Вид вкладок", null);
            Add(tl, "Одинаковые, открытая на плашке", delegate { Z.TabLook = 1; Changed(); }, Z.TabLook == 1);
            Add(tl, "Просто названия", delegate { Z.TabLook = 0; Changed(); }, Z.TabLook == 0);
            MenuItem t = Add(m, "Заголовок", null);
            foreach (int x in new[] { 11, 13, 16 }) { int n = x; Add(t, n == 11 ? "Мелкий" : n == 13 ? "Средний" : "Крупный", delegate { Z.TitleSize = n; Changed(); }, Z.TitleSize == n); }
            MenuItem fo = Add(t, "Шрифт", null);
            foreach (string x in new[] { "Segoe UI", "Bahnschrift", "Calibri", "Cambria", "Consolas", "Georgia", "Verdana" }) { string n = x; Add(fo, n, delegate { Z.Font = n; Changed(); }, Z.Font == n); }
            Add(t, "Значок папки", delegate { Z.FolderMark = !Z.FolderMark; Changed(); }, Z.FolderMark);
            Add(t, "По центру", delegate { Z.TitleCenter = !Z.TitleCenter; Changed(); }, Z.TitleCenter);
            m.Items.Add(new Separator());
            Add(m, "Скопировать оформление", delegate { app.StyleClip = Z; });
            Add(m, "Вставить оформление", delegate { app.Step("оформление"); App.CopyLook(app.StyleClip, Z); Refilled(); Place(); }).IsEnabled = app.StyleClip != null && app.StyleClip != Z;
            Add(m, "Применить ко всем полкам", delegate { app.LookToAll(Z); });
            Add(m, "Сбросить оформление…", delegate
            {
                if (MessageBox.Show("Вернуть этой полке обычное оформление?", "Полки", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                app.Step("оформление"); App.CopyLook(new Zone(), Z); Refilled(); Place();
            });
        }

        public void BeginRename()
        {
            editing = true; editor.Text = Cur.Title;
            editor.Visibility = Visibility.Visible; tabs.Visibility = Visibility.Hidden;
            Activate();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { editor.Focus(); editor.SelectAll(); }));
        }

        void EndRename(bool ok)
        {
            if (!editing) return;
            editing = false;
            editor.Visibility = Visibility.Collapsed; tabs.Visibility = Visibility.Visible;
            if (ok && editor.Text.Trim() != "" && editor.Text.Trim() != Cur.Title) { app.Step("название полки"); Cur.Title = editor.Text.Trim(); Changed(); }
        }
    }
}
