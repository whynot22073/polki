using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using VB = Microsoft.VisualBasic;
using WF = System.Windows.Forms;

namespace Polki
{
    class App : Application
    {
        public App() { undo = new UndoLog(this); saver.Tick += delegate { SaveNow(); }; }

        static readonly string[][] Cats =
        {
            new[] { "apps", "Программы", "1" }, new[] { "games", "Игры", "3" }, new[] { "folders", "Папки", "5" },
            new[] { "docs", "Документы", "2" }, new[] { "media", "Медиа", "4" }, new[] { "other", "Разное", "0" }
        };

        public static double Scale = 1;
        public static Style ScrollStyle;
        public static ControlTemplate ScrollTemplate;
        static string dataDir, pipeName;
        static bool askAutorun = true; // у пробной копии с отдельной папкой настроек не спрашиваем
        public static string Version { get { return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(2); } }

        public Config Cfg = new Config();
        public readonly List<ZoneWindow> Shelves = new List<ZoneWindow>();
        public readonly HashSet<ZoneWindow> Marked = new HashSet<ZoneWindow>();
        public Zone StyleClip;
        public bool Peeking, DesktopActive;
        readonly DispatcherTimer deskWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        PageDots dotsWnd;
        public string KeyErrors = "";
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        readonly DispatcherTimer sync = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        readonly DispatcherTimer peekWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        WF.NotifyIcon tray;
        readonly WF.ContextMenuStrip trayMenu = new WF.ContextMenuStrip(); // только список пунктов, показывает его система
        HwndSource msgWnd;
        Window toast, frame;
        Native.POINT drawFrom;
        IntPtr peekFore;
        string layoutKey;
        bool shown = true, iconsHiddenByQuick, quitting;

        static string ConfigPath { get { return Path.Combine(dataDir, "polki.json"); } }
        static string SnapDir { get { return Path.Combine(dataDir, "snapshots"); } }
        static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        public static void Start(string[] argv)
        {
            var args = argv.ToList();
            bool guarded = args.Remove("--guarded"), auto = args.Remove("--auto");
            string data = null;
            dataDir = Path.GetDirectoryName(Exe);
            int d = args.IndexOf("--data");
            string own = ""; // у копии с отдельной папкой данных свои замок и канал команд
            if (d >= 0 && d + 1 < args.Count)
            {
                dataDir = data = Path.GetFullPath(args[d + 1]).TrimEnd('\\'); args.RemoveRange(d, 2);
                own = "." + BitConverter.ToString(System.Security.Cryptography.MD5.Create().ComputeHash(System.Text.Encoding.UTF8.GetBytes(dataDir.ToLowerInvariant())), 0, 6);
            }
            bool layout = args.Remove("--layout"), first;
            string cmd = args.Count > 0 ? string.Join("\t", args) : "show";
            pipeName = "Polki." + System.Diagnostics.Process.GetCurrentProcess().SessionId + "." + Environment.UserName + own;
            using (var mutex = new Mutex(true, "Polki.SingleInstance" + own, out first))
            {
                if (!first) { if (!auto) Send(cmd); return; } // автозагрузка сработала второй — уже открыто
                if (auto) { if (data == null && !Autostart.Allowed()) return; Autostart.WaitDesktop(); }
                if (cmd == "quit") return;
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Guard.Begin(own, data, guarded);
                if (data == null) ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(5000); Autostart.Mend(); }); else askAutorun = false;
                // Код, нужный при запуске, готовится заранее на свободных ядрах
                try { System.Runtime.ProfileOptimization.SetProfileRoot(dataDir); System.Runtime.ProfileOptimization.StartProfile("start.jit"); } catch (Exception ex) { Log(ex); }
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log(e.ExceptionObject as Exception); };
                app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e) { Log(e.Exception); e.Handled = true; };
                app.Startup += delegate
                {
                    app.Init(layout);
                    if (auto) { app.Cfg.LastAuto = Autostart.Report(); app.Save(); }
                    new Thread(app.Listen) { IsBackground = true }.Start();
                    if (args.Count > 0) app.Command(cmd);
                    if (guarded) After(1500, delegate { app.Toast("Полки закрылись из-за сбоя и открылись снова"); });
                };
                app.SessionEnding += delegate { app.Flush(); if (app.Cfg.HideIcons || app.iconsHiddenByQuick) DesktopIcons.SetVisible(true); };
                app.Run();
                GC.KeepAlive(mutex);
            }
        }

        // ---- команды от второй копии: Polki.exe peek, page 2, snapshot Имя … ----
        static void Send(string cmd)
        {
            try
            {
                using (var p = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    p.Connect(3000);
                    using (var w = new StreamWriter(p)) w.WriteLine(cmd);
                }
            }
            catch (Exception ex) { Log(ex); }
        }

        void Listen()
        {
            while (!quitting)
            {
                try
                {
                    using (var p = new NamedPipeServerStream(pipeName, PipeDirection.In, 1))
                    {
                        p.WaitForConnection();
                        using (var r = new StreamReader(p))
                        {
                            string line = r.ReadLine();
                            if (line != null) Dispatcher.BeginInvoke(new Action(delegate { Command(line); }));
                        }
                    }
                }
                catch (Exception ex) { Log(ex); Thread.Sleep(500); }
            }
        }

        void Command(string line)
        {
            string[] a = line.Split(new[] { '\t' }, 2);
            string arg = a.Length > 1 ? a[1].Replace('\t', ' ') : "";
            int n;
            switch (a[0].ToLowerInvariant())
            {
                case "show": SetShown(true, false); break;
                case "hide": SetShown(false, false); break;
                case "toggle": SetShown(!shown, false); break;
                case "peek": TogglePeek(); break;
                case "page": if (int.TryParse(arg, out n)) GoPage(n); break;
                case "next": GoPage(Cfg.Page % Cfg.Pages + 1); break;
                case "snapshot": Snapshot(arg == "" ? DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") : arg); break;
                case "restore": Restore(arg); break;
                case "undo": Undo(); break;
                case "rules": ApplyRules(); break;
                case "swap": SwapScreens(); break;
                case "layout": Layout(); break;
                case "private": Cfg.Private = !Cfg.Private; ApplySettings(); Save(); break;
                case "settings": new SettingsWindow(this).Show(); break;
                case "editrules": new RulesWindow(this).Show(); break;
                case "quit": Quit(); break;
            }
        }

        // Подробная запись для разбора ошибок: включается файлом trace.on в папке программы
        public static bool Tracing;
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        public static void Trace(string s)
        {
            if (Tracing) try { File.AppendAllText(Path.Combine(dataDir, "trace.log"), clock.ElapsedMilliseconds + " " + s + "\r\n"); } catch { }
        }

        public static void Log(Exception ex)
        {
            try { File.AppendAllText(Path.Combine(dataDir, "polki.log"), DateTime.Now + " " + ex + "\r\n"); } catch { }
        }

        public static Rect WorkArea(double x, double y)
        {
            var r = WF.Screen.FromPoint(new System.Drawing.Point((int)(x * Scale), (int)(y * Scale))).WorkingArea;
            return new Rect(r.Left / Scale, r.Top / Scale, r.Width / Scale, r.Height / Scale);
        }

        public static Rect ScreenArea(double x, double y)
        {
            var r = WF.Screen.FromPoint(new System.Drawing.Point((int)(x * Scale), (int)(y * Scale))).Bounds;
            return new Rect(r.Left / Scale, r.Top / Scale, r.Width / Scale, r.Height / Scale);
        }

        public bool Light
        {
            get
            {
                if (Cfg.Theme != "auto") return Cfg.Theme == "light";
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && Equals(k.GetValue("AppsUseLightTheme"), 1);
            }
        }

        // ---- несколько полок сразу ----
        public void Mark(ZoneWindow w, bool on)
        {
            if (on) Marked.Add(w); else Marked.Remove(w);
            DesktopMouse.HasMarks = Marked.Count > 0;
            w.ApplyHover();
        }

        public void Unselect(ZoneWindow except) { foreach (ZoneWindow w in Shelves) if (w != except) w.Unselect(); }

        public static Border NewBand()
        {
            Color c = SystemParameters.WindowGlassColor, f = c; f.A = 70;
            return new Border { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(c), Background = new SolidColorBrush(f), CornerRadius = new CornerRadius(3), Visibility = Visibility.Collapsed };
        }

        public void WatchMouse()
        {
            if (Cfg.HideIcons) { DesktopMouse.Set(false, false); ShowSurface(); }
            else { DropSurface(); DesktopMouse.Set(Cfg.QuickHide, Cfg.DrawZones); }
        }

        Surface surface;
        public string[] DragFiles; public Zone DragFrom; // что сейчас тащат с полки
        public bool AnySelected { get { return Shelves.Any(w => w.SelectedCount > 0); } }

        void ShowSurface()
        {
            if (surface == null) { surface = new Surface(this); surface.Show(); surface.Own(); }
            if (focus == null) { focus = new FocusHolder(this); focus.Show(); }
            surface.Fit(); SinkSurface();
        }

        void DropSurface()
        {
            if (focus != null) { try { focus.Dispose(); } catch (Exception ex) { Log(ex); } focus = null; }
            if (surface == null) return;
            try { surface.Dispose(); } catch (Exception ex) { Log(ex); }
            surface = null;
        }

        bool sinking;
        public void SinkSurface()
        {
            if (surface == null || sinking || !surface.IsHandleCreated) return;
            sinking = true;
            try { if (surface.Above(new HashSet<IntPtr>(Shelves.Select(w => w.Handle2)))) surface.Sink(); }
            finally { sinking = false; }
        }
        FocusHolder focus;
        public void TakeFocus() { if (focus != null) focus.Take(); }
        public void HoldFocus() { if (focus != null) focus.Hold(); }

        public void SelectLoose()
        {
            ZoneWindow w = Loose.FirstOrDefault();
            if (w != null) { w.SelectAll(); w.Activate(); }
        }

        // Ctrl+V на рабочем столе: вырезанное переносим, скопированное копируем
        public void PasteToDesktop()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return;
                string[] files = Clipboard.GetFileDropList().Cast<string>().ToArray();
                var how = Clipboard.GetData("Preferred DropEffect") as MemoryStream;
                bool move = how != null && how.ReadByte() == 2;
                ZoneWindow.Transfer(files, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), move);
                if (move) Clipboard.Clear();
            }
            catch (Exception ex) { Log(ex); }
        }

        public void QuickHide() { SetShown(!shown, true); }
        public void WheelPage(int dir) { if (Cfg.Pages > 1) GoPage((Cfg.Page - 1 + dir + Cfg.Pages) % Cfg.Pages + 1); }
        public void DrawBegin(Native.POINT p) { drawFrom = p; ShowFrame(p); }
        public void DrawTo(Native.POINT p) { ShowFrame(p); }

        IEnumerable<ZoneWindow> Loose { get { return Shelves.Where(w => w.Z.Bare && w.IsVisible); } }

        // Слежение за курсором, пока зажата кнопка
        readonly DispatcherTimer track = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        Action<Native.POINT> trackMove, trackEnd;
        int released;

        void Track(Action<Native.POINT> move, Action<Native.POINT> end)
        {
            trackMove = move; trackEnd = end; released = 0;
            track.Start();
        }

        void TrackTick()
        {
            Native.POINT p = DesktopMouse.CursorAt();
            if (trackMove != null) trackMove(p);
            released = DesktopMouse.Pressed() ? 0 : released + 1;
            if (released > 12) TrackDone(p, trackEnd); // отпускание потерялось — завершаем сами
        }

        void TrackDone(Native.POINT p, Action<Native.POINT> end)
        {
            if (!track.IsEnabled) return;
            track.Stop(); trackMove = null;
            end(p);
        }

        public void PickBegin(Native.POINT p)
        {
            bool add = (WF.Control.ModifierKeys & WF.Keys.Control) != 0;
            drawFrom = p;
            if (!add) Unselect(null);
            foreach (ZoneWindow w in Loose) w.StartPick(add);
        }

        public void PickTo(Native.POINT p)
        {
            if (Tracing) Trace("pick to " + p.X + "," + p.Y + " frame=" + (frame == null ? "none" : frame.IsVisible + " " + frame.Left + "," + frame.Top + " " + frame.Width + "x" + frame.Height) + " loose=" + Loose.Count());
            if (frame == null && Math.Abs(p.X - drawFrom.X) < 4 && Math.Abs(p.Y - drawFrom.Y) < 4) return;
            ShowFrame(p, true);
            var r = new Rect(new Point(drawFrom.X / Scale, drawFrom.Y / Scale), new Point(p.X / Scale, p.Y / Scale));
            foreach (ZoneWindow w in Loose) { Rect q = r; q.Offset(-w.Left, -w.Top); w.Pick(q, w); }
        }

        public void PickDone(Native.POINT p)
        {
            PickTo(p); // даже если движений не было видно, рамка считается от нажатия до отпускания
            if (frame == null) return;
            frame.Close(); frame = null;
            ZoneWindow t = Loose.FirstOrDefault(w => w.SelectedCount > 0);
            if (t != null) t.Activate(); // чтобы работали Enter, Ctrl+A и Ctrl+C
        }

        public void ClearMarks() { foreach (ZoneWindow w in Marked.ToList()) Mark(w, false); }

        void SwapScreens()
        {
            WF.Screen[] s = WF.Screen.AllScreens;
            if (s.Length != 2) return;
            Step("обмен мониторов");
            foreach (Zone z in Cfg.Zones.Where(q => q.Host == null))
            {
                var at = WF.Screen.FromPoint(new System.Drawing.Point((int)((z.X + 10) * Scale), (int)((z.Y + 10) * Scale)));
                var to = s[0].Equals(at) ? s[1] : s[0];
                z.X += (to.WorkingArea.X - at.WorkingArea.X) / Scale; z.Y += (to.WorkingArea.Y - at.WorkingArea.Y) / Scale;
                RememberLayout(z);
            }
            Save();
            foreach (ZoneWindow w in Shelves) w.Place();
        }

        void ShowDots()
        {
            if (!Cfg.PageDots || Cfg.Pages < 2 || !shown) { if (dotsWnd != null) dotsWnd.Hide(); return; }
            if (dotsWnd == null) dotsWnd = new PageDots();
            dotsWnd.Update(Cfg.Page, Cfg.Pages, GoPage); dotsWnd.Show(); SinkSurface();
        }

        void WatchDesktop()
        {
            IntPtr f = Native2.GetForegroundWindow();
            uint pid; Native2.GetWindowThreadProcessId(f, out pid);
            bool on = pid == System.Diagnostics.Process.GetCurrentProcess().Id || DesktopMouse.IsShell(f);
            if (on == DesktopActive) return;
            DesktopActive = on;
            foreach (ZoneWindow w in Shelves) w.ApplyHover();
        }

        void Init(bool layoutNow)
        {
            // Прозрачные окна видеокарта всё равно возвращает через память: без неё быстрее запуск и на 50 МБ меньше расход
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96.0;
            ScrollStyle = (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
 <Setter Property='Width' Value='8'/><Setter Property='MinWidth' Value='8'/>
 <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
  <Track x:Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
   <Border Background='#70FFFFFF' CornerRadius='2' Margin='1,2,3,2'/>
  </ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track>
 </ControlTemplate></Setter.Value></Setter>
</Style>");
            // полоса прокрутки лежит поверх содержимого и не отнимает место у значков
            ScrollTemplate = (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollViewer'>
 <Grid Background='{TemplateBinding Background}'>
  <ScrollContentPresenter x:Name='PART_ScrollContentPresenter'/>
  <ScrollBar x:Name='PART_VerticalScrollBar' HorizontalAlignment='Right' Value='{TemplateBinding VerticalOffset}' Maximum='{TemplateBinding ScrollableHeight}'
   ViewportSize='{TemplateBinding ViewportHeight}' Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'/>
 </Grid>
</ControlTemplate>");
            try { File.Delete(Path.Combine(Path.GetDirectoryName(Exe), "Polki.old.exe")); } catch { } // остаётся после обновления
            Tracing = File.Exists(Path.Combine(dataDir, "trace.on"));
            Icons.Start(dataDir);
            bool fresh = !Load();
            ReadDesks();
            Desks.Watch(delegate { Dispatcher.BeginInvoke(new Action(delegate { ReadDesks(); if (Cfg.Zones.Any(z => z.Desk != null)) { EndPeek(); ApplyVisibility(); } })); });
            layoutKey = ScreenKey();
            UseLayout();

            var p = new HwndSourceParameters("PolkiMessages") { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 };
            msgWnd = new HwndSource(p);
            uint taskbar = Native.RegisterWindowMessage("TaskbarCreated");
            msgWnd.AddHook(delegate(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
            {
                if (msg == 0x312)
                {
                    int id = (int)w;
                    if (id == 1) SetShown(!shown, false);
                    else if (id == 2) TogglePeek();
                    else if (id == 3) GoPage(Cfg.Page % Cfg.Pages + 1);
                    else if (id == 4) GoPage((Cfg.Page + Cfg.Pages - 2) % Cfg.Pages + 1);
                    else if (id == 9) EndPeek(true);
                }
                else if ((uint)msg == taskbar) After(1500, delegate { ApplyIcons(); Rebuild(); }); // проводник перезапустился
                return IntPtr.Zero;
            });

            tray = new WF.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Exe), Text = "Полки " + Version, Visible = true };
            tray.MouseUp += delegate(object s, WF.MouseEventArgs e)
            {
                if (e.Button != WF.MouseButtons.Right) return;
                BuildTray(); NativeMenu.Show(msgWnd.Handle, trayMenu.Items);
            };
            tray.DoubleClick += delegate { SetShown(!shown, false); };
            BuildTray();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate { After(800, delegate { layoutKey = ScreenKey(); UseLayout(); foreach (var w in Shelves) w.Place(); if (surface != null) surface.Fit(); }); }));
            };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += delegate(object s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
            {
                if (e.Category == Microsoft.Win32.UserPreferenceCategory.Desktop)
                    Dispatcher.BeginInvoke(new Action(delegate { AreaChanged(); foreach (var w in Shelves) if (w.Z.Color == -2 || w.Z.Matte) w.Look(); })); // сменились обои или место панели задач
                else if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Cfg.Theme == "auto")
                    Dispatcher.BeginInvoke(new Action(delegate { foreach (var w in Shelves) { w.Look(); w.Fill(); } }));
            };

            DesktopMouse.DoubleClick = delegate(Native.POINT pt) { if (!DesktopMouse.OnIcon(pt)) SetShown(!shown, true); };
            DesktopMouse.Wheel = WheelPage;
            DesktopMouse.Click = delegate { ClearMarks(); if ((WF.Control.ModifierKeys & WF.Keys.Control) == 0) Unselect(null); };
            track.Tick += delegate { TrackTick(); };
            deskWatch.Tick += delegate { WatchDesktop(); };
            DesktopMouse.DrawStart = delegate(Native.POINT pt) { drawFrom = pt; ShowFrame(pt); Track(delegate(Native.POINT q) { ShowFrame(q); }, DrawDone); };
            DesktopMouse.DrawEnd = delegate(Native.POINT pt) { TrackDone(pt, DrawDone); };
            peekWatch.Tick += delegate { PeekTick(); };

            sync.Tick += delegate { sync.Stop(); SyncDesktop(); };
            foreach (string dir in Desktops())
            {
                try
                {
                    var w = new FileSystemWatcher(dir) { EnableRaisingEvents = true };
                    Action kick = delegate { Dispatcher.BeginInvoke(new Action(delegate { sync.Stop(); sync.Start(); })); };
                    w.Created += delegate { kick(); }; w.Deleted += delegate { kick(); };
                    w.Renamed += delegate(object s, RenamedEventArgs e) { Dispatcher.BeginInvoke(new Action(delegate { Renamed(e.OldFullPath, e.FullPath); kick(); })); };
                    watchers.Add(w);
                }
                catch (Exception ex) { Log(ex); }
            }

            AreaChanged();
            Rebuild();
            if (layoutNow) Layout();
            else if (fresh)
            {
                if (MessageBox.Show("Разложить содержимое рабочего стола по полкам?\n\nФайлы останутся на своих местах. Обычные значки будут скрыты, пока программа работает; вернуть их можно в меню у часов.",
                    "Полки", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) { Layout(); Cfg.HideIcons = true; }
                else NewZone(null);
                Save();
                if (askAutorun && !Autostart.On() && MessageBox.Show("Открывать «Полки» вместе с Windows?\n\nИзменить это можно в настройках: значок у часов, правая кнопка, «Настройки…».",
                    "Полки", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) Autostart.Set(true);
            }
            else SyncDesktop();
            ApplySettings();
            var daily = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            daily.Tick += delegate { DailySnapshot(); };
            daily.Start(); DailySnapshot();
            After(4000, delegate { if (askAutorun) TellMark(WebMark.Exe, false); });
            After(12000, Native2.Trim); // всё нужное для запуска больше не понадобится
        }

        // Панель задач переехала или сменила размер: уступаем ей место и отодвигаем полки, которые она закрыла
        string areas = "";
        void AreaChanged()
        {
            if (surface != null) surface.Fit();
            string now = string.Join("|", WF.Screen.AllScreens.Select(s => s.WorkingArea.ToString()));
            if (now == areas) return;
            bool first = areas == ""; areas = now;
            if (first) return;
            foreach (ZoneWindow w in Shelves) w.Place(); // сохранённое место не меняется: вернётся панель — вернутся и полки
            ShowDots();
        }

        void ApplyIcons() { DesktopIcons.SetVisible(!Cfg.HideIcons && !iconsHiddenByQuick); }

        public void ApplySettings()
        {
            if (Cfg.HideIcons || iconsHiddenByQuick || iconsTouched) ApplyIcons();
            iconsTouched = Cfg.HideIcons;
            RegisterKeys();
            WatchMouse();
            deskWatch.IsEnabled = Cfg.Reveal == "desktop" && (Cfg.Private || Cfg.Zones.Any(z => z.Private));
            ShowDots();
            foreach (var w in Shelves) w.Look();
        }
        bool iconsTouched; // значки спрятали мы, а не сам пользователь

        void RegisterKeys()
        {
            string[] keys = { Cfg.KeyHide, Cfg.KeyPeek, Cfg.KeyNext, Cfg.KeyPrev };
            var bad = new List<string>();
            for (int i = 0; i < keys.Length; i++)
            {
                Native2.UnregisterHotKey(msgWnd.Handle, i + 1);
                if (string.IsNullOrEmpty(keys[i])) continue;
                uint mod = 0x4000, vk = 0;
                foreach (string part in keys[i].Split('+'))
                {
                    if (part == "Ctrl") mod |= 2; else if (part == "Alt") mod |= 1; else if (part == "Shift") mod |= 4; else if (part == "Win") mod |= 8;
                    else { Key k; if (Enum.TryParse(part, true, out k)) vk = (uint)KeyInterop.VirtualKeyFromKey(k); }
                }
                if (vk == 0 || !Native.RegisterHotKey(msgWnd.Handle, i + 1, mod, vk)) bad.Add(keys[i]);
            }
            KeyErrors = bad.Count == 0 ? "" : "Сочетание занято другой программой: " + string.Join(", ", bad);
        }

        static void After(int ms, Action a)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); a(); };
            t.Start();
        }

        // ---- хранение ----
        static Config Read(string file)
        {
            var c = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Config>(File.ReadAllText(file));
            if (c == null || c.Zones == null) throw new InvalidDataException("Пустые настройки");
            var d = new Config();
            c.Ignored = c.Ignored ?? d.Ignored; c.Rules = c.Rules ?? d.Rules; c.Usage = c.Usage ?? d.Usage; c.Layouts = c.Layouts ?? d.Layouts;
            foreach (Zone z in c.Zones) z.Items = z.Items ?? new List<string>();
            // вкладка без своей главной полки становится обычной полкой
            foreach (Zone z in c.Zones) if (z.Host != null && !c.Zones.Any(h => h.Id == z.Host && h.Host == null && h != z)) z.Host = null;
            c.Pages = Math.Max(1, Math.Min(9, c.Pages)); c.Page = Math.Max(1, Math.Min(c.Pages, c.Page));
            return c;
        }

        bool Load()
        {
            if (!File.Exists(ConfigPath)) return false;
            try { Cfg = Read(ConfigPath); return true; }
            catch (Exception ex)
            {
                Log(ex);
                try { File.Copy(ConfigPath, ConfigPath + ".bad", true); } catch { }
                Cfg = new Config();
                return false;
            }
        }

        // Запись на диск заметно дольше самого изменения, поэтому пишем в фоне и не чаще трёх раз в секунду
        readonly DispatcherTimer saver = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        System.Threading.Tasks.Task writing = System.Threading.Tasks.Task.Factory.StartNew(delegate { });
        bool dirty;
        public void Save() { dirty = true; if (!saver.IsEnabled) saver.Start(); }

        void SaveNow()
        {
            saver.Stop();
            if (!dirty) return;
            dirty = false;
            string text = Text();
            writing = writing.ContinueWith(delegate { Write(ConfigPath, text); });
        }

        // Дождаться записи: перед выходом
        public void Flush() { SaveNow(); try { writing.Wait(5000); } catch (Exception ex) { Log(ex); } }

        string Text() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(Cfg); }

        static void Write(string file, string text)
        {
            try
            {
                string tmp = file + ".tmp";
                File.WriteAllText(tmp, text);
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            }
            catch (Exception ex) { Log(ex); }
        }

        // ---- снимки ----
        static string SnapFile(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
            return Path.Combine(SnapDir, name + ".json");
        }

        void Snapshot(string name) { Directory.CreateDirectory(SnapDir); Write(SnapFile(name), Text()); }

        static List<string> Snapshots()
        {
            return !Directory.Exists(SnapDir) ? new List<string>() : new DirectoryInfo(SnapDir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTime).Select(f => Path.GetFileNameWithoutExtension(f.Name)).ToList();
        }

        void Restore(string name)
        {
            string f = SnapFile(name);
            if (!File.Exists(f)) return;
            Config c;
            try { c = Read(f); } catch (Exception ex) { Log(ex); MessageBox.Show("Снимок повреждён.", "Полки"); return; }
            if (name != "Перед восстановлением") Snapshot("Перед восстановлением");
            KeepNotes(Cfg, c);
            Cfg = c; undo.Clear(); UseLayout(); Save(); shown = true; iconsHiddenByQuick = false;
            Rebuild(); SyncDesktop(); iconsTouched = true; ApplySettings();
        }

        // Снимок возвращает раскладку, а не старый текст: заметки остаются такими, какие есть
        public static void KeepNotes(Config now, Config back)
        {
            foreach (Zone n in now.Zones.Where(z => z.Note != null))
            {
                Zone b = back.Zones.FirstOrDefault(z => z.Id == n.Id);
                if (b != null) { b.Note = n.Note; continue; }
                if (!back.Zones.Any(z => z.Id == n.Host)) n.Host = null;
                back.Zones.Add(n);
            }
        }

        // Показать заметку, найденную поиском
        public void ShowNote(Zone z)
        {
            ZoneWindow w = Shelves.FirstOrDefault(q => TabsOf(q.Z).Contains(z));
            if (w == null) return;
            if (finder != null) { FindBox f = finder; finder = null; f.Close(); }
            if (!w.Z.AllPages && w.Z.Page != Cfg.Page) { Cfg.Page = w.Z.Page; ApplyVisibility(); }
            if (w.Cur != z) w.Select(z);
            w.EditNote();
        }

        // Автозапуск включён, а Windows каждый раз спрашивает разрешение. Сами напоминаем один раз на каждый новый файл программы
        MarkWindow markWnd;
        public void TellMark(string file, bool asked)
        {
            if (!Autostart.On() || !WebMark.On(file)) return;
            string id = File.GetLastWriteTimeUtc(file).Ticks + "|" + file;
            if (!asked && Cfg.MarkTold == id) return;
            Cfg.MarkTold = id; Save();
            if (markWnd != null) { markWnd.Activate(); return; }
            markWnd = new MarkWindow(file);
            markWnd.Closed += delegate { markWnd = null; };
            markWnd.Show(); markWnd.Activate();
        }

        void DailySnapshot()
        {
            if (!Cfg.AutoSnapshot) return;
            string name = "Авто " + DateTime.Now.ToString("yyyy-MM-dd");
            if (!File.Exists(SnapFile(name))) Snapshot(name);
            foreach (string old in Snapshots().Where(s => s.StartsWith("Авто ")).OrderByDescending(s => s).Skip(7)) try { File.Delete(SnapFile(old)); } catch { }
        }

        // ---- отмена ----
        readonly UndoLog undo;
        public string UndoName { get { return undo.Next; } }
        // Вызывать перед изменением полок
        public void Step(string name) { undo.Begin(name, layoutKey); }

        public void Undo()
        {
            bool rebuild; var changed = new HashSet<string>();
            string name = undo.Back(layoutKey, out rebuild, changed);
            if (name == null) { Toast("Отменять нечего"); return; }
            foreach (Zone z in Cfg.Zones) RememberLayout(z);
            Save();
            if (rebuild) Rebuild();
            else foreach (ZoneWindow w in Shelves)
                if (changed.Contains(w.Z.Id) || changed.Contains(w.Cur.Id)) { w.Place(); w.Look(); w.Fill(); }
            SyncDesktop(); ShowDots(); WatchMouse();
            Toast("Отменено: " + name);
        }

        // ---- своя раскладка для каждого набора мониторов ----
        static string ScreenKey() { return string.Join("|", WF.Screen.AllScreens.Select(s => s.Bounds.X + "," + s.Bounds.Y + "," + s.Bounds.Width + "x" + s.Bounds.Height).OrderBy(s => s)); }

        void UseLayout()
        {
            Dictionary<string, double[]> l;
            if (!Cfg.Layouts.TryGetValue(layoutKey, out l))
            {
                Cfg.Layouts[layoutKey] = Cfg.Zones.ToDictionary(z => z.Id, z => new[] { z.X, z.Y, z.W, z.H });
                return;
            }
            double[] r;
            foreach (Zone z in Cfg.Zones) if (l.TryGetValue(z.Id, out r) && r != null && r.Length == 4) { z.X = r[0]; z.Y = r[1]; z.W = r[2]; z.H = r[3]; }
        }

        public void RememberLayout(Zone z)
        {
            if (layoutKey == null) return;
            if (!Cfg.Layouts.ContainsKey(layoutKey)) Cfg.Layouts[layoutKey] = new Dictionary<string, double[]>();
            Cfg.Layouts[layoutKey][z.Id] = new[] { z.X, z.Y, z.W, z.H };
        }

        // Программа обновилась и сменила значок, а мы показываем прежний
        public void RefreshIcons() { Icons.Forget(); foreach (ZoneWindow w in Shelves) w.Fill(); }

        // ---- виртуальные столы ----
        public List<Desks.Desk> DeskList = new List<Desks.Desk>();
        public string Desk; // текущий; null — неизвестен

        void ReadDesks() { DeskList = Desks.All(); Desk = Desks.Current(); }

        // Полка со стола, которого больше нет, видна везде
        bool Here(Zone z) { return z.Desk == null || Desk == null || z.Desk == Desk || !DeskList.Any(d => d.Id == z.Desk); }

        public void ToDesk(Zone z, Desks.Desk d)
        {
            Step("виртуальный стол");
            z.Desk = d == null ? null : d.Id;
            Save(); ApplyVisibility();
            if (!Here(z)) Toast("«" + z.Title + "» теперь на столе «" + d.Name + "»");
        }

        // ---- видимость, страницы, показ поверх окон ----
        void Rebuild()
        {
            EndPeek();
            ClearMarks();
            if (dotsWnd != null) { try { dotsWnd.Close(); } catch (Exception ex) { Log(ex); } dotsWnd = null; } // после перезапуска проводника окно уже уничтожено
            foreach (var w in Shelves.ToList()) { try { w.Close(); } catch (Exception ex) { Log(ex); } }
            Shelves.Clear();
            foreach (Zone z in Cfg.Zones.Where(q => q.Host == null)) Open(z);
            ShowDots();
            if (surface != null) { DropSurface(); ShowSurface(); }
        }

        ZoneWindow Open(Zone z)
        {
            var w = new ZoneWindow(this, z);
            Shelves.Add(w);
            ApplyVisibility(w);
            return w;
        }

        void Reopen(Zone z)
        {
            CloseOf(z);
            Open(z);
        }

        void CloseOf(Zone z)
        {
            foreach (var w in Shelves.Where(q => q.Z == z).ToList()) { Mark(w, false); Shelves.Remove(w); w.Close(); }
        }

        void ApplyVisibility(ZoneWindow w)
        {
            bool page = w.Z.AllPages || w.Z.Page == Cfg.Page;
            if (page && Here(w.Z) && (shown || w.Z.KeepVisible)) w.Show(); else w.Hide();
        }

        public void ApplyVisibility() { foreach (var w in Shelves) ApplyVisibility(w); ShowDots(); }

        void SetShown(bool on, bool withIcons)
        {
            shown = on;
            if (!on) EndPeek();
            ApplyVisibility();
            bool quick = !on && withIcons;
            if (quick != iconsHiddenByQuick) { iconsHiddenByQuick = quick; ApplyIcons(); }
        }

        public void GoPage(int n)
        {
            if (n < 1 || n > Cfg.Pages) return;
            Cfg.Page = n; shown = true;
            ApplyVisibility(); Save();
            if (Cfg.Pages > 1) Toast("Страница " + n + " из " + Cfg.Pages);
        }

        void RemovePage()
        {
            if (Cfg.Pages < 2) return;
            Step("удаление страницы");
            int p = Cfg.Page;
            foreach (Zone z in Cfg.Zones) if (z.Page > p || z.Page == p && p > 1) z.Page--;
            Cfg.Pages--; GoPage(Math.Max(1, p - 1));
        }

        void Toast(string text)
        {
            if (toast != null) toast.Close();
            Rect wa = WorkArea(0, 0);
            double wide = Math.Max(260, text.Length * 8.5 + 40);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false,
                Topmost = false, IsHitTestVisible = false, Width = wide, Height = 50, Left = wa.Left + (wa.Width - wide) / 2, Top = wa.Bottom - 90,
                Content = new Border
                {
                    CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(220, 32, 36, 43)),
                    Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            toast = w; w.Show();
            After(1100 + text.Length * 20, delegate { w.Close(); if (toast == w) toast = null; });
        }

        void TogglePeek()
        {
            if (Peeking) { EndPeek(true); return; }
            if (!shown) SetShown(true, false);
            Peeking = true;
            peekFore = peekBack = Native2.GetForegroundWindow();
            foreach (var w in Shelves) { w.Layer(); w.Look(); }
            Native.RegisterHotKey(msgWnd.Handle, 9, 0x4000, 0x1B); // Esc закрывает
            peekWatch.Start();
            if (Cfg.PeekFind) { finder = new FindBox(this); finder.Show(); }
        }

        FindBox finder; IntPtr peekBack; // строка поиска и окно, которое было активно до показа
        public void TypeInPeek(string text) { if (finder == null) { finder = new FindBox(this); finder.Show(); } finder.Put(text); }

        void PeekTick()
        {
            // Переключились в другое окно — полки уходят вниз
            IntPtr f = Native2.GetForegroundWindow();
            uint pid; Native2.GetWindowThreadProcessId(f, out pid);
            if (pid == System.Diagnostics.Process.GetCurrentProcess().Id) peekFore = IntPtr.Zero; // мы стали активны: возврат в прежнее окно тоже закрывает показ
            else if (f != IntPtr.Zero && f != peekFore) EndPeek();
        }

        public void EndPeek() { EndPeek(false); }

        // back — вернуть активность окну, поверх которого показывали полки
        public void EndPeek(bool back)
        {
            if (!Peeking) return;
            Peeking = false; peekWatch.Stop();
            Native2.UnregisterHotKey(msgWnd.Handle, 9);
            if (finder != null) { FindBox f = finder; finder = null; f.Close(); }
            foreach (var w in Shelves) { w.Layer(); w.Look(); }
            if (back && peekBack != IntPtr.Zero && !DesktopMouse.IsShell(peekBack)) Native2.SetForegroundWindow(peekBack);
        }

        // ---- рисование полки мышью ----
        void ShowFrame(Native.POINT p, bool pick = false)
        {
            if (frame == null)
            {
                frame = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false,
                    Topmost = true, IsHitTestVisible = false, MinWidth = 1, MinHeight = 1,
                    Content = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), BorderBrush = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(60, 76, 195, 217)) }
                };
                if (pick) { Border b = NewBand(); b.Visibility = Visibility.Visible; frame.Content = b; }
                // рамка не должна сама попадать под мышь
                frame.SourceInitialized += delegate { IntPtr h = new WindowInteropHelper(frame).Handle; Native.SetLong(h, -20, (IntPtr)(Native.GetLong(h, -20) | 0x080000A0)); };
            }
            frame.Left = Math.Min(p.X, drawFrom.X) / Scale; frame.Top = Math.Min(p.Y, drawFrom.Y) / Scale;
            frame.Width = Math.Abs(p.X - drawFrom.X) / Scale + 1; frame.Height = Math.Abs(p.Y - drawFrom.Y) / Scale + 1;
            if (!frame.IsVisible) frame.Show();
        }

        public void DrawDone(Native.POINT p)
        {
            if (frame != null) { frame.Close(); frame = null; }
            var r = new Rect(new Point(drawFrom.X / Scale, drawFrom.Y / Scale), new Point(p.X / Scale, p.Y / Scale));
            if (DesktopMouse.Lasso)
            {
                ClearMarks();
                foreach (ZoneWindow w in Shelves) if (w.IsVisible && !w.Z.Bare && r.IntersectsWith(new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight))) Mark(w, true);
                return;
            }
            if (r.Width < 60 || r.Height < 50) return;
            var m = new ContextMenu();
            Action<string, Action> add = delegate(string t, Action a) { var i = new MenuItem { Header = t }; i.Click += delegate { a(); }; m.Items.Add(i); };
            add("Создать полку здесь", delegate { NewZone(null, r); });
            add("Создать полку из папки…", delegate { string f = AskFolder(); if (f != null) NewZone(f, r); });
            add("Создать полку-поиск…", delegate { NewFindZone(r); });
            add("Создать заметку", delegate { NewNote(r); });
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { NativeMenu.Show(msgWnd.Handle, m); }));
        }

        // ---- полки и вкладки ----
        public List<Zone> TabsOf(Zone host) { return new[] { host }.Concat(Cfg.Zones.Where(z => z.Host == host.Id)).ToList(); }

        void Refill(Zone z) { foreach (var w in Shelves) if (w.Cur == z) w.Fill(); }

        public void NewZone(string folder, Rect? at = null, string find = null, Cond more = null, string title = null, bool note = false)
        {
            Step(note ? "новая заметка" : "новая полка");
            Zone z;
            if (at != null) z = new Zone { X = at.Value.X, Y = at.Value.Y, W = Math.Max(150, at.Value.Width), H = Math.Max(90, at.Value.Height) };
            else
            {
                Native.POINT p; Native.GetCursorPos(out p);
                Rect wa = WorkArea(p.X / Scale, p.Y / Scale);
                z = new Zone { X = wa.Left + (wa.Width - 340) / 2, Y = wa.Top + (wa.Height - 250) / 2 };
                while (Cfg.Zones.Any(o => Math.Abs(o.X - z.X) < 5 && Math.Abs(o.Y - z.Y) < 5)) { z.X += 30; z.Y += 30; }
            }
            z.Color = Cfg.Zones.Count % ZoneWindow.ColorNames.Length; z.Page = Cfg.Page;
            if (note) { z.Note = ""; z.Title = title; z.Color = 5; }
            else if (find != null)
            {
                z.Folder = folder ?? ""; z.Find = find; z.Title = title ?? find;
                if (more != null) { z.Kind = more.Kind; z.Days = more.Days; z.MinMB = more.MinMB; }
                z.Sort = "date"; z.View = 2; // сверху самое свежее
                if (at == null) { z.X -= 70; z.W = 480; }
            }
            else if (folder != null) { z.Folder = folder; z.Title = Shell.Label(folder); z.Sort = "name"; }
            if (Cfg.NewOnDesk && DeskList.Count > 1) z.Desk = Desk;
            Cfg.Zones.Add(z); RememberLayout(z); Save(); SetShown(true, false);
            ZoneWindow w = Open(z);
            if (note) w.EditNote(); else if (folder == null && find == null) w.BeginRename();
        }

        public static string AskFolder(string what = "Какую папку показывать на полке?")
        {
            using (var d = new WF.FolderBrowserDialog { Description = what })
                return d.ShowDialog() == WF.DialogResult.OK ? d.SelectedPath : null;
        }

        public void NewFolderZone() { string f = AskFolder(); if (f != null) NewZone(f); }

        public void NewNote() { NewNote(null); }
        void NewNote(Rect? at) { NewZone(null, at, null, null, "Заметка", true); }

        public void NewFindZone() { NewFindZone(null); }
        void NewFindZone(Rect? at)
        {
            new FindWindow(new Cond(), "", true, delegate(Cond c, string where, string title) { NewZone(where, at, c.Text, c, title); }).Show();
        }

        public void NewTab(ZoneWindow w)
        {
            Step("новая вкладка");
            var z = new Zone { Title = "Вкладка " + (TabsOf(w.Z).Count + 1), Host = w.Z.Id, IconSize = w.Cur.IconSize, View = w.Cur.View };
            Cfg.Zones.Add(z);
            w.Select(z); w.BeginRename();
        }

        public void Merge(Zone from, Zone to)
        {
            if (from == to || from.Host != null || to.Host != null) return;
            Step("объединение во вкладки");
            foreach (Zone t in TabsOf(from)) t.Host = to.Id;
            to.Active = from.Active ?? from.Id; from.Active = null;
            Save();
            Dispatcher.BeginInvoke(new Action(delegate { CloseOf(from); Reopen(to); }));
        }

        public static void CopyLook(Zone a, Zone b)
        {
            b.Color = a.Color; b.Custom = a.Custom; b.Opacity = a.Opacity; b.Corner = a.Corner; b.TitleSize = a.TitleSize; b.TitleCenter = a.TitleCenter;
            b.TitleHover = a.TitleHover; b.Clean = a.Clean; b.HeadH = a.HeadH; b.Matte = a.Matte; b.Outline = a.Outline; b.FolderMark = a.FolderMark; b.Font = a.Font; b.Dim = a.Dim; b.Private = a.Private; b.Blur = a.Blur; b.Tint = a.Tint; b.TabLook = a.TabLook;
        }

        public void LookToAll(Zone z)
        {
            Step("оформление всех полок");
            foreach (Zone o in Cfg.Zones) if (o != z) CopyLook(z, o);
            Save();
            foreach (var w in Shelves) { w.Look(); w.Fill(); }
        }

        // Вынимает полку из окна; если она была главной, место занимает следующая вкладка
        Zone TakeOut(Zone z)
        {
            Zone host = z.Host == null ? z : Cfg.Zones.First(q => q.Id == z.Host);
            Zone left = host;
            if (host == z)
            {
                List<Zone> rest = TabsOf(z).Where(t => t != z).ToList();
                left = rest.FirstOrDefault();
                if (left == null) return null;
                CopyLook(z, left);
                left.X = z.X; left.Y = z.Y; left.W = z.W; left.H = z.H; left.Page = z.Page; left.AllPages = z.AllPages; left.Desk = z.Desk; left.Rolled = z.Rolled; left.KeepVisible = z.KeepVisible;
                foreach (Zone t in rest) t.Host = t == left ? null : left.Id;
                RememberLayout(left);
            }
            z.Host = null; z.Active = null; left.Active = null;
            return left;
        }

        public void Split(ZoneWindow w)
        {
            Step("отделение вкладки");
            Zone z = w.Cur, old = w.Z;
            Zone left = TakeOut(z);
            if (left == null) return;
            CopyLook(left, z);
            z.W = left.W; z.H = left.H; z.X = left.X + 40; z.Y = left.Y + 40; z.Page = left.Page; z.AllPages = left.AllPages; z.Desk = left.Desk; z.Rolled = false;
            RememberLayout(z); Save();
            CloseOf(old); Reopen(left); Open(z);
        }

        public void DeleteZone(Zone z)
        {
            Step((z.Note != null ? "удаление заметки «" : "удаление полки «") + z.Title + "»");
            // Иначе убранные вместе с полкой файлы сразу разошлись бы по другим полкам
            foreach (string p in z.Items) if (!Cfg.Ignored.Contains(p, StringComparer.OrdinalIgnoreCase)) Cfg.Ignored.Add(p);
            Zone host = z.Host == null ? z : Cfg.Zones.First(q => q.Id == z.Host);
            Zone left = TakeOut(z);
            Cfg.Zones.Remove(z); Cfg.Rules.RemoveAll(r => r.ZoneId == z.Id);
            foreach (var l in Cfg.Layouts.Values) l.Remove(z.Id);
            CloseOf(host);
            if (left != null) Reopen(left);
            Save();
        }

        public void RemoveItem(Zone z, string path)
        {
            Step("значки убраны с полки");
            z.Items.RemoveAll(i => Shell.Same(i, path));
            Cfg.Ignored.Add(path);
            Save(); Refill(z);
        }

        public void AddItems(Zone z, string[] files, int at, string fromId)
        {
            Step("перенос значков");
            Zone src = Cfg.Zones.FirstOrDefault(q => q.Id == fromId);
            foreach (string f in files)
            {
                int old = z.Items.FindIndex(i => Shell.Same(i, f));
                if (old >= 0) { z.Items.RemoveAt(old); if (old < at) at--; }
                if (src != null && src != z && src.Holds()) src.Items.RemoveAll(i => Shell.Same(i, f));
                Cfg.Ignored.RemoveAll(i => Shell.Same(i, f));
                z.Items.Insert(Math.Min(at++, z.Items.Count), f);
            }
            Save(); Refill(z);
            if (src != null && src != z) Refill(src);
        }

        // Значок бросили на пустое место рабочего стола
        public void DropOnDesktop(string[] files, Native.POINT p, Zone from)
        {
            Step("перенос значков");
            ZoneWindow w = Loose.FirstOrDefault();
            if (w == null && !Cfg.HideIcons) { foreach (string f in files) RemoveItem(from, f); return; } // там и так виден обычный значок
            if (w == null)
            {
                Rect wa = WorkArea(p.X / Scale, p.Y / Scale);
                var z = new Zone { Title = "Рабочий стол", Bare = true, IconSize = 48, X = wa.Left + 4, Y = wa.Top + 4, W = wa.Width - 8, H = wa.Height - 8, Page = Cfg.Page };
                Cfg.Zones.Add(z); RememberLayout(z);
                w = Open(z); w.UpdateLayout(); WatchMouse();
            }
            AddItems(w.Cur, files, w.IndexAt(p.X / Scale, p.Y / Scale), from.Id);
        }

        public void Used(string path)
        {
            int n; Cfg.Usage.TryGetValue(path, out n);
            Cfg.Usage[path] = n + 1; Save();
            foreach (var w in Shelves) if (w.Cur.Sort == "usage") w.Fill();
        }

        // ---- рабочий стол ----
        static List<string> Desktops()
        {
            return new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory }
                .Select(f => Environment.GetFolderPath(f)).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public void Renamed(string from, string to)
        {
            undo.Renamed(from, to);
            foreach (Zone z in Cfg.Zones)
            {
                int i = z.Items.FindIndex(p => Shell.Same(p, from));
                if (i < 0) continue;
                z.Items[i] = to; Refill(z);
            }
            Save();
        }

        static bool OnDesk(string p, List<string> desks) { return !Shell.IsVirtual(p) && desks.Any(d => Shell.Same(d, Path.GetDirectoryName(p))); }

        Zone ByRule(string p)
        {
            foreach (Rule r in Cfg.Rules)
            {
                Zone z = Cfg.Zones.FirstOrDefault(q => q.Id == r.ZoneId && q.Holds());
                if (z != null && Rules.Match(r, p)) return z;
            }
            return null;
        }

        void SyncDesktop()
        {
            if (!Cfg.Zones.Any(z => z.Category != null) && Cfg.Rules.Count == 0) return;
            List<string> desks = Desktops();
            var all = new List<string>();
            foreach (string d in desks)
            {
                try { all.AddRange(Directory.GetFileSystemEntries(d).Where(p => !Shell.Hidden(p))); }
                catch (Exception ex) { Log(ex); return; }
            }
            var dirty = new HashSet<Zone>();
            foreach (Zone z in Cfg.Zones.Where(q => q.Holds()))
                if (z.Items.RemoveAll(p => OnDesk(p, desks) && !Shell.Exists(p)) > 0) dirty.Add(z);
            var known = new HashSet<string>(Cfg.Zones.SelectMany(z => z.Items).Concat(Cfg.Ignored), StringComparer.OrdinalIgnoreCase);
            foreach (string p in all.OrderBy(Shell.Label, StringComparer.CurrentCultureIgnoreCase))
            {
                if (known.Contains(p)) continue;
                string c = Shell.CategoryOf(p);
                Zone z = ByRule(p) ?? Cfg.Zones.FirstOrDefault(q => q.Category == c) ?? Cfg.Zones.FirstOrDefault(q => q.Category == "other");
                if (z != null) { z.Items.Add(p); dirty.Add(z); }
            }
            if (dirty.Count == 0) return;
            Save();
            foreach (Zone z in dirty) Refill(z);
        }

        public void ApplyRules()
        {
            Step("раскладка по правилам");
            List<string> desks = Desktops();
            foreach (Zone z in Cfg.Zones.Where(q => q.Holds()).ToList())
                foreach (string p in z.Items.Where(i => OnDesk(i, desks)).ToList())
                {
                    Zone to = ByRule(p);
                    if (to == null || to == z) continue;
                    z.Items.Remove(p);
                    if (!to.Items.Contains(p, StringComparer.OrdinalIgnoreCase)) to.Items.Add(p);
                }
            Save(); SyncDesktop();
            foreach (var w in Shelves) w.Fill();
        }

        void Layout()
        {
            Step("раскладка стола по полкам");
            Cfg.Ignored.Clear();
            var present = new HashSet<string>(Desktops().SelectMany(d => Directory.GetFileSystemEntries(d)).Where(p => !Shell.Hidden(p)).Select(Shell.CategoryOf));
            present.Add("apps");
            Rect wa = WorkArea(0, 0);
            const double w = 424, h = 300, gap = 8;
            int rows = Math.Max(1, (int)((wa.Height - gap) / (h + gap))), n = 0;
            foreach (string[] c in Cats)
            {
                if (!present.Contains(c[0]) || Cfg.Zones.Any(z => z.Category == c[0])) continue;
                var zone = new Zone { Title = c[1], Category = c[0], Color = int.Parse(c[2]), W = w, H = h, Page = Cfg.Page };
                Rect r;
                do // первое свободное место, от левого верхнего угла
                {
                    r = new Rect(wa.Left + gap + n / rows * (w + gap), wa.Top + gap + n % rows * (h + gap), w, h);
                    n++;
                } while (n < 60 && Cfg.Zones.Any(z => z.Host == null && !z.Bare && new Rect(z.X, z.Y, z.W, z.H).IntersectsWith(r)));
                zone.X = r.X; zone.Y = r.Y;
                if (c[0] == "apps")
                    foreach (string v in new[] { Shell.Computer, Shell.Bin })
                        if (!Cfg.Zones.Any(z => z.Items.Contains(v))) zone.Items.Add(v);
                Cfg.Zones.Add(zone); RememberLayout(zone);
                Open(zone);
            }
            SyncDesktop(); Save();
        }

        // ---- меню у часов ----
        void BuildTray()
        {
            WF.ToolStripItemCollection m = trayMenu.Items;
            m.Clear();
            Tray(m, shown ? "Скрыть полки" : "Показать полки", delegate { SetShown(!shown, false); }).ShortcutKeyDisplayString = Cfg.KeyHide;
            if (UndoName != null) Tray(m, "Отменить: " + UndoName.Replace("&", "&&"), Undo);
            Tray(m, "Показать поверх окон", TogglePeek).ShortcutKeyDisplayString = Cfg.KeyPeek;
            m.Add(new WF.ToolStripSeparator());
            Tray(m, "Новая полка", delegate { NewZone(null); });
            Tray(m, "Новая полка из папки…", NewFolderZone);
            Tray(m, "Новая полка-поиск…", NewFindZone);
            Tray(m, "Новая заметка", NewNote);
            Tray(m, "Разложить рабочий стол по полкам", delegate { SetShown(true, false); Layout(); });
            Tray(m, "Правила раскладки…", delegate { new RulesWindow(this).Show(); });
            m.Add(new WF.ToolStripSeparator());

            WF.ToolStripItemCollection pg = Tray(m, "Страницы", null).DropDownItems;
            for (int i = 1; i <= Cfg.Pages; i++) { int n = i; Tray(pg, "Страница " + n, delegate { GoPage(n); }, Cfg.Page == n); }
            pg.Add(new WF.ToolStripSeparator());
            Tray(pg, "Добавить страницу", delegate { Cfg.Pages++; GoPage(Cfg.Pages); }).Enabled = Cfg.Pages < 9;
            Tray(pg, "Убрать текущую (полки перейдут на соседнюю)", RemovePage).Enabled = Cfg.Pages > 1;

            WF.ToolStripItemCollection sn = Tray(m, "Снимки раскладки", null).DropDownItems;
            Tray(sn, "Сделать снимок…", delegate
            {
                string n = VB.Interaction.InputBox("Название снимка:", "Полки", DateTime.Now.ToString("yyyy-MM-dd HH-mm")).Trim();
                if (n != "") Snapshot(n);
            });
            Tray(sn, "Открыть папку снимков", delegate { Directory.CreateDirectory(SnapDir); Shell.Open(SnapDir, false); });
            sn.Add(new WF.ToolStripSeparator());
            foreach (string s in Snapshots().Take(25))
            {
                string name = s;
                WF.ToolStripItemCollection one = Tray(sn, name.Replace("&", "&&"), null).DropDownItems;
                Tray(one, "Восстановить", delegate { Restore(name); });
                Tray(one, "Удалить снимок", delegate { if (MessageBox.Show("Удалить снимок «" + name + "»?", "Полки", MessageBoxButton.YesNo) == MessageBoxResult.Yes) File.Delete(SnapFile(name)); });
            }

            Tray(m, "Поменять мониторы местами", SwapScreens).Enabled = WF.Screen.AllScreens.Length == 2;
            m.Add(new WF.ToolStripSeparator());
            Tray(m, "Приватный режим", delegate { Command("private"); }, Cfg.Private);
            Tray(m, "Закрепить полки на месте", delegate { Cfg.Locked = !Cfg.Locked; Save(); }, Cfg.Locked);
            Tray(m, "Настройки…", delegate { new SettingsWindow(this).Show(); });
            m.Add(new WF.ToolStripSeparator());
            Tray(m, "Выход", Quit);
        }

        WF.ToolStripMenuItem Tray(WF.ToolStripItemCollection to, string text, Action act, bool check = false)
        {
            var i = new WF.ToolStripMenuItem(text) { Checked = check };
            // Выполняем после закрытия меню, чтобы диалоги не конфликтовали с ним
            if (act != null) i.Click += delegate { Dispatcher.BeginInvoke(act); };
            to.Add(i);
            return i;
        }

        void Quit()
        {
            if (quitting) return;
            quitting = true;
            EndPeek(); Save(); Flush();
            if (Cfg.HideIcons || iconsHiddenByQuick) DesktopIcons.SetVisible(true);
            DesktopMouse.Set(false, false); DropSurface();
            tray.Visible = false; tray.Dispose();
            Shutdown();
        }
    }
}
