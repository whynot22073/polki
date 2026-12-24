using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WF = System.Windows.Forms;

namespace Polki
{
    static class Native2
    {
        [StructLayout(LayoutKind.Sequential)] struct Accent { public int State, Flags, Color, Anim; }
        [StructLayout(LayoutKind.Sequential)] struct AttrData { public int Attr; public IntPtr Data; public int Size; }
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref AttrData d);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfo(int a, int n, StringBuilder s, int f);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);

        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
        // Окно остаётся на экране, но не попадает в запись и демонстрацию
        public static bool Capture(IntPtr h, bool visible) { return SetWindowDisplayAffinity(h, visible ? 0u : 0x11u); }

        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr h, IntPtr min, IntPtr max);
        public static void Trim()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr h, string name, IntPtr v);
        // Метка для панели задач: это окно не полноэкранная программа, уступать ему место не нужно
        public static void NotFullscreen(IntPtr h) { SetProp(h, "NonRudeHWND", (IntPtr)1); }

        static BitmapSource wallSmall;
        public static BitmapSource Wallpaper() { WallpaperColor(); return wallSmall; }

        // Размывает сама Windows прямо под окном: живые обои двигаются и под полкой, процессор не занят.
        // corner: 1 прямые углы, 2 круглые, 3 слегка скруглённые
        static readonly Dictionary<IntPtr, int> blurred = new Dictionary<IntPtr, int>();
        public static void Blur(IntPtr h, bool on, int corner = 1)
        {
            int was; blurred.TryGetValue(h, out was);
            if (was == (on ? corner : 0)) return;
            if (on) blurred[h] = corner; else blurred.Remove(h);
            var a = new Accent { State = on ? 3 : 0 };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(a));
            try
            {
                Marshal.StructureToPtr(a, p, false);
                var d = new AttrData { Attr = 19, Data = p, Size = Marshal.SizeOf(a) };
                SetWindowCompositionAttribute(h, ref d);
                int round = on ? corner : 1;
                DwmSetWindowAttribute(h, 33, ref round, 4);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        static string wallKey; static int wallColor = 0x20242B;
        public static int WallpaperColor()
        {
            try
            {
                var s = new StringBuilder(520);
                SystemParametersInfo(0x73, 520, s, 0);
                string f = s.ToString();
                if (!File.Exists(f)) f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (!File.Exists(f)) return wallColor;
                string key = f + File.GetLastWriteTimeUtc(f).Ticks;
                if (key == wallKey) return wallColor;
                var b = new BitmapImage();
                b.BeginInit(); b.UriSource = new Uri(f); b.DecodePixelWidth = 48; b.CacheOption = BitmapCacheOption.OnLoad; b.EndInit();
                var c = new FormatConvertedBitmap(b, PixelFormats.Bgr32, null, 0);
                var px = new byte[c.PixelWidth * c.PixelHeight * 4];
                c.CopyPixels(px, c.PixelWidth * 4, 0);
                long r = 0, g = 0, bl = 0; int n = px.Length / 4;
                for (int i = 0; i < px.Length; i += 4) { bl += px[i]; g += px[i + 1]; r += px[i + 2]; }
                double k = Math.Min(1, 62.0 * n / Math.Max(1, (r * 3 + g * 6 + bl) / 10)); // затемняем, чтобы белый текст читался
                c.Freeze(); wallSmall = c;
                wallKey = key;
                wallColor = (int)(r * k / n) << 16 | (int)(g * k / n) << 8 | (int)(bl * k / n);
            }
            catch (Exception ex) { App.Log(ex); }
            return wallColor;
        }
    }

    // ---------- Мышь на пустом рабочем столе ----------
    static class DesktopMouse
    {
        [StructLayout(LayoutKind.Sequential)] struct Info { public Native.POINT Pt; public int Data, Flags, Time; public IntPtr Extra; }
        delegate IntPtr Proc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Proc p, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int k);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint t, uint m, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
        [DllImport("oleacc.dll")] static extern int AccessibleObjectFromPoint(Native.POINT p, out Accessibility.IAccessible a, [MarshalAs(UnmanagedType.Struct)] out object child);

        static uint thread;
        static Proc proc; // держим ссылку, чтобы сборщик мусора не убрал обработчик
        static IntPtr hook;
        static bool drawing;
        static Native.POINT last; static int lastTime;
        public static volatile bool QuickHide, Draw, Lasso, HasMarks;
        public static Action<Native.POINT> Click;
        // Над настоящим рабочим столом движения с зажатой кнопкой до перехватчика не доходят, поэтому курсор опрашиваем сами
        public static Func<Native.POINT> CursorAt = delegate { Native.POINT p; Native.GetCursorPos(out p); return p; };
        public static Func<bool> Pressed = delegate { return (GetAsyncKeyState(WF.SystemInformation.MouseButtonsSwapped ? 2 : 1) & 0x8000) != 0; };
        public static Action<Native.POINT> DoubleClick, DrawStart, DrawEnd;
        public static Action<int> Wheel;

        public static void Set(bool quickHide, bool draw)
        {
            QuickHide = quickHide; Draw = draw;
            bool want = quickHide || draw;
            if (want && thread == 0)
            {
                var ready = new ManualResetEvent(false);
                // Отдельный поток: занятость программы не должна тормозить мышь
                var t = new Thread(delegate()
                {
                    thread = GetCurrentThreadId();
                    proc = OnMouse;
                    hook = SetWindowsHookEx(14, proc, GetModuleHandle(null), 0);
                    WF.Application.DoEvents();
                    ready.Set();
                    WF.Application.Run();
                    UnhookWindowsHookEx(hook);
                }) { IsBackground = true, Priority = ThreadPriority.Highest };
                t.SetApartmentState(ApartmentState.STA);
                t.Start(); ready.WaitOne(2000);
            }
            else if (!want && thread != 0) { PostThreadMessage(thread, 0x12, IntPtr.Zero, IntPtr.Zero); thread = 0; }
        }

        static bool OnDesktop(Native.POINT p) { return IsShell(WindowFromPoint(p)); }
        public static bool UnderCursor() { Native.POINT p; Native.GetCursorPos(out p); return OnDesktop(p); }

        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
        // Список файлов есть и в окнах проводника, нужен только рабочий стол
        public static bool IsShell(IntPtr h)
        {
            var s = new StringBuilder(64); GetClassName(GetAncestor(h, 2), s, 64);
            return s.ToString() == "Progman" || s.ToString() == "WorkerW";
        }

        static void Post(Action<Native.POINT> a, Native.POINT p)
        {
            if (a != null) Application.Current.Dispatcher.BeginInvoke(a, p);
        }

        static IntPtr OnMouse(int code, IntPtr w, IntPtr l)
        {
            int m = (int)w;
            if (code >= 0 && (m == 0x201 || m == 0x202 && drawing || m == 0x20A))
            {
                try
                {
                    var i = (Info)Marshal.PtrToStructure(l, typeof(Info));
                    bool alt = (GetAsyncKeyState(0x12) & 0x8000) != 0;
                    if (drawing)
                    {
                        if (m == 0x202) { drawing = false; Post(DrawEnd, i.Pt); return (IntPtr)1; }
                    }
                    else if (m == 0x20A) { if (alt && OnDesktop(i.Pt)) { int d = i.Data >> 16; Application.Current.Dispatcher.BeginInvoke(Wheel, d < 0 ? 1 : -1); return (IntPtr)1; } }
                    else if (m == 0x201 && OnDesktop(i.Pt))
                    {
                        if (alt && Draw) { drawing = true; Lasso = (GetAsyncKeyState(0x11) & 0x8000) != 0; Post(DrawStart, i.Pt); return (IntPtr)1; }
                        bool dbl = i.Time - lastTime <= WF.SystemInformation.DoubleClickTime && Math.Abs(i.Pt.X - last.X) < 5 && Math.Abs(i.Pt.Y - last.Y) < 5;
                        last = i.Pt; lastTime = dbl ? 0 : i.Time;
                        Post(Click, i.Pt);
                        if (dbl && QuickHide) Post(DoubleClick, i.Pt);
                    }
                    else if (m == 0x201) lastTime = 0;
                }
                catch { }
            }
            return CallNextHookEx(hook, code, w, l);
        }

        // Двойной щелчок по значку — это запуск, а не скрытие
        public static bool OnIcon(Native.POINT p)
        {
            try
            {
                Accessibility.IAccessible a; object child;
                if (AccessibleObjectFromPoint(p, out a, out child) != 0) return false;
                return Convert.ToInt32(a.get_accRole(child)) == 34; // ROLE_SYSTEM_LISTITEM
            }
            catch { return false; }
        }
    }

    // ---------- Активное окно вместо рабочего стола ----------
    // Пока активен сам рабочий стол, мышь может не доходить до других программ (так бывает из-за сторонних утилит).
    // Поэтому активность забирает это окно в одну точку. Меню проводника при этом не трогаем.
    class FocusHolder : WF.Form
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);

        readonly App app;
        readonly WF.Timer check = new WF.Timer { Interval = 150 };
        int idle;
        DateTime hold = DateTime.MinValue;
        public void Hold() { hold = DateTime.Now.AddSeconds(2); } // сейчас откроется меню рабочего стола

        public FocusHolder(App app)
        {
            this.app = app;
            Text = "Полки: фокус"; FormBorderStyle = WF.FormBorderStyle.None; ShowInTaskbar = false; AutoScaleMode = WF.AutoScaleMode.None; KeyPreview = true;
            StartPosition = WF.FormStartPosition.Manual; BackColor = System.Drawing.Color.Black; Opacity = 0.005; MinimumSize = new System.Drawing.Size(1, 1);
            Bounds = new System.Drawing.Rectangle(0, 0, 1, 1);
            // опрос вместо событий: о переходе на рабочий стол по Win+D событие приходит не всегда
            check.Tick += delegate
            {
                IntPtr f = Native2.GetForegroundWindow();
                if (f == IntPtr.Zero || !DesktopMouse.IsShell(f)) { idle = 0; return; }
                // ждём чуть больше полусекунды: за это время проводник успевает открыть меню
                if (DateTime.Now < hold || MenuOpen()) { idle = 0; return; }
                if (++idle >= 4) Take();
            };
            check.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override WF.CreateParams CreateParams { get { WF.CreateParams p = base.CreateParams; p.ExStyle |= 0x80; return p; } }

        public void Take()
        {
            Native2.SetForegroundWindow(Handle);
            if (App.Tracing) App.Trace("take focus -> " + (Native2.GetForegroundWindow() == Handle));
        }

        // Открыто ли старое меню проводника. Новое меню Windows 11 само становится активным окном, его ловить не нужно
        static bool MenuOpen()
        {
            uint shell; Native2.GetWindowThreadProcessId(Native.FindWindow("Progman", null), out shell);
            bool open = false;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint pid; Native2.GetWindowThreadProcessId(h, out pid);
                if (pid != shell || !Native.IsWindowVisible(h)) return true;
                var s = new StringBuilder(100); GetClassName(h, s, 100);
                string c = s.ToString();
                open = c == "#32768";
                return !open;
            }, IntPtr.Zero);
            return open;
        }

        protected override void OnKeyDown(WF.KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Control && e.KeyCode == WF.Keys.A) app.SelectLoose();
            else if (e.Control && e.KeyCode == WF.Keys.V) app.PasteToDesktop();
            else if (e.Control && e.KeyCode == WF.Keys.Z) app.Undo();
        }

        protected override void OnFormClosing(WF.FormClosingEventArgs e)
        {
            if (e.CloseReason == WF.CloseReason.UserClosing) e.Cancel = true; // Alt+F4
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing) { if (disposing) { check.Dispose(); } base.Dispose(disposing); }
    }

    // ---------- Где сейчас панели задач ----------
    static class Taskbars
    {
        [StructLayout(LayoutKind.Sequential)] struct BarData { public int Size; public IntPtr Wnd; public uint Msg, Edge; public Native.RECT Rc; public IntPtr Param; }
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint what, ref BarData d);

        static System.Drawing.Rectangle[] last = new System.Drawing.Rectangle[0];
        static int when;

        // Панель, которая прячется сама, не считаем: место под ней принадлежит столу, а выезжает она поверх всех
        static bool Hides() { var d = new BarData(); d.Size = Marshal.SizeOf(d); return ((int)SHAppBarMessage(4, ref d) & 1) != 0; }

        public static System.Drawing.Rectangle[] Now()
        {
            var l = new List<System.Drawing.Rectangle>();
            if (!Hides())
                foreach (string c in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
                    for (IntPtr h = IntPtr.Zero; (h = Native.FindWindowEx(IntPtr.Zero, h, c, null)) != IntPtr.Zero;)
                    {
                        Native.RECT r;
                        if (Native.IsWindowVisible(h) && Native.GetWindowRect(h, out r) && r.R > r.L && r.B > r.T) l.Add(System.Drawing.Rectangle.FromLTRB(r.L, r.T, r.R, r.B));
                    }
            last = l.ToArray(); when = Environment.TickCount;
            return last;
        }

        public static bool Has(int x, int y)
        {
            if (Environment.TickCount - when > 200) Now();
            return last.Any(b => b.Contains(x, y));
        }
    }

    // ---------- Невидимая поверхность рабочего стола ----------
    // Пока обычные значки скрыты, мышь на пустом месте принимает она. Подслушивать мышь у проводника нельзя:
    // когда активен рабочий стол, Windows не отдаёт другим программам ни движений, ни состояния кнопки.
    class Surface : WF.Form
    {
        readonly App app;
        readonly WF.Timer back = new WF.Timer { Interval = 300 };
        bool picking, drawing, giving;
        int free;

        public Surface(App app)
        {
            this.app = app;
            Text = "Полки: поверхность"; FormBorderStyle = WF.FormBorderStyle.None; ShowInTaskbar = false; AutoScaleMode = WF.AutoScaleMode.None;
            StartPosition = WF.FormStartPosition.Manual; BackColor = System.Drawing.Color.Black; Opacity = 0.005; // 1 из 255: не видно, но мышь ловит
            AllowDrop = true;
            Fit();
            back.Tick += delegate
            {
                free = DesktopMouse.Pressed() ? 0 : free + 1;
                if (free < 2) return;
                back.Stop(); Through(false);
            };
        }

        // Только рабочая область, без панели задач. Окно размером ровно с экран Windows считает полноэкранной программой
        // и убирает панель под него: панель видно, а щелчки достаются этому окну
        public void Fit() { Fit(WF.Screen.AllScreens.Select(s => Tuple.Create(s.Bounds, s.WorkingArea)).ToArray(), Taskbars.Now()); }

        // bars — где панели задач находятся на самом деле: снизу, сверху или сбоку. Программы, которые меняют панель,
        // не всегда сообщают об этом Windows, поэтому одной рабочей области мало
        public void Fit(Tuple<System.Drawing.Rectangle, System.Drawing.Rectangle>[] screens, System.Drawing.Rectangle[] bars)
        {
            var parts = new List<System.Drawing.Rectangle>();
            foreach (var s in screens)
            {
                System.Drawing.Rectangle w = s.Item2;
                if (w == s.Item1) w.Height--; // панель скрывается сама: рабочая область равна экрану
                parts.Add(w);
            }
            System.Drawing.Rectangle all = parts.Aggregate(System.Drawing.Rectangle.Union);
            var shape = new System.Drawing.Region(System.Drawing.Rectangle.Empty);
            foreach (System.Drawing.Rectangle w in parts) shape.Union(new System.Drawing.Rectangle(w.X - all.X, w.Y - all.Y, w.Width, w.Height));
            foreach (System.Drawing.Rectangle b in bars) shape.Exclude(new System.Drawing.Rectangle(b.X - all.X, b.Y - all.Y, b.Width, b.Height));
            System.Drawing.Region old = Region;
            Bounds = all; Region = shape;
            if (old != null) old.Dispose();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override WF.CreateParams CreateParams { get { WF.CreateParams p = base.CreateParams; p.ExStyle |= 0x08000080; return p; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero) Native.SetLong(Handle, -8, progman);
            Native2.NotFullscreen(Handle);
            Sink();
        }

        // WinForms при показе назначает своего владельца, возвращаем рабочий стол: иначе Win+D спрячет поверхность
        public void Own()
        {
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero) Native.SetLong(Handle, -8, progman);
        }

        // Самое нижнее окно: сразу над обоями, под всеми полками
        // 0x200: не трогать окно-владельца, иначе вслед за ним переставляются и все полки
        public void Sink() { if (IsHandleCreated) Native.SetWindowPos(Handle, (IntPtr)1, 0, 0, 0, 0, 0x213); }

        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
        // Есть ли под поверхностью какая-нибудь из этих полок
        public bool Above(HashSet<IntPtr> shelves)
        {
            for (IntPtr h = GetWindow(Handle, 2); h != IntPtr.Zero; h = GetWindow(h, 2)) if (shelves.Contains(h)) return true;
            return false;
        }

        protected override void WndProc(ref WF.Message m)
        {
            if (App.Tracing && (m.Msg >= 0x200 && m.Msg <= 0x20E || m.Msg == 0x215 || m.Msg == 0x1F || m.Msg == 0x21 || m.Msg == 8 || m.Msg == 6))
                App.Trace("surface 0x" + m.Msg.ToString("X") + " w=0x" + m.WParam.ToInt64().ToString("X") + " l=0x" + m.LParam.ToInt64().ToString("X") + " capture=" + Capture + " fore=" + Native2.GetForegroundWindow());
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // не становиться активным окном
            // Курсор над панелью задач, а мышь достаётся нам: панель только что появилась или переехала. Уступаем место до щелчка
            if (m.Msg == 0x84 && !picking && !drawing && Taskbars.Has((short)(m.LParam.ToInt64() & 0xFFFF), (short)(m.LParam.ToInt64() >> 16 & 0xFFFF)))
            {
                if (!giving) { giving = true; BeginInvoke(new Action(delegate { giving = false; Fit(); })); }
                m.Result = (IntPtr)0; return; // щелчок в этом месте не наш
            }
            if (m.Msg == 0x46)
            {
                var p = (Native.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(Native.WINDOWPOS));
                if ((p.flags & 4) == 0) { p.after = (IntPtr)1; p.flags |= 0x200; Marshal.StructureToPtr(p, m.LParam, false); }
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(WF.FormClosingEventArgs e)
        {
            if (e.CloseReason == WF.CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        Native.POINT At(WF.MouseEventArgs e) { return new Native.POINT { X = Left + e.X, Y = Top + e.Y }; }

        protected override void OnMouseDown(WF.MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != WF.MouseButtons.Left) return;
            Finish(At(e));
            bool alt = (ModifierKeys & WF.Keys.Alt) != 0, ctrl = (ModifierKeys & WF.Keys.Control) != 0;
            if (alt && app.Cfg.DrawZones) { drawing = true; DesktopMouse.Lasso = ctrl; app.DrawBegin(At(e)); return; }
            app.ClearMarks();
            if (e.Clicks == 2 && app.Cfg.QuickHide) { app.QuickHide(); return; }
            picking = true; app.PickBegin(At(e));
        }

        protected override void OnMouseMove(WF.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (picking) app.PickTo(At(e)); else if (drawing) app.DrawTo(At(e));
        }

        protected override void OnMouseUp(WF.MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == WF.MouseButtons.Left)
            {
                bool wasPick = picking;
                Finish(At(e));
                if (wasPick && !app.AnySelected) app.TakeFocus(); // обычный щелчок убирает активность с прежнего окна
            }
            else if (e.Button == WF.MouseButtons.Right)
            {
                // меню рабочего стола показывает сам проводник
                app.HoldFocus();
                IntPtr v = FocusDesktop();
                Native2.PostMessage(v, 0x7B, v, (IntPtr)((At(e).Y & 0xFFFF) << 16 | At(e).X & 0xFFFF));
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && (picking || drawing)) Finish(DesktopMouse.CursorAt());
        }

        void Finish(Native.POINT p)
        {
            if (App.Tracing && (picking || drawing)) App.Trace("finish at " + p.X + "," + p.Y + " " + new System.Diagnostics.StackTrace(1, false).GetFrame(0).GetMethod().Name);
            if (picking) { picking = false; app.PickDone(p); }
            if (drawing) { drawing = false; app.DrawDone(p); }
        }

        protected override void OnMouseWheel(WF.MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & WF.Keys.Alt) != 0) app.WheelPage(e.Delta < 0 ? 1 : -1);
        }

        static IntPtr FocusDesktop()
        {
            Native2.SetForegroundWindow(Native.FindWindow("Progman", null));
            return DesktopIcons.DefView();
        }

        // Свои значки принимаем сами, всё остальное пропускаем к проводнику: он умеет любые файлы, ссылки и картинки
        protected override void OnDragEnter(WF.DragEventArgs e)
        {
            base.OnDragEnter(e);
            if (app.DragFiles != null) { e.Effect = WF.DragDropEffects.Link; return; }
            e.Effect = WF.DragDropEffects.None;
            Through(true); free = 0; back.Start();
        }

        protected override void OnDragOver(WF.DragEventArgs e)
        {
            base.OnDragOver(e);
            e.Effect = app.DragFiles != null ? WF.DragDropEffects.Link : WF.DragDropEffects.None;
        }

        protected override void OnDragDrop(WF.DragEventArgs e)
        {
            base.OnDragDrop(e);
            string[] files = app.DragFiles; Zone from = app.DragFrom;
            if (files != null) BeginInvoke(new Action(delegate { app.DropOnDesktop(files, new Native.POINT { X = e.X, Y = e.Y }, from); }));
        }

        void Through(bool on)
        {
            int x = Native.GetLong(Handle, -20);
            Native.SetLong(Handle, -20, (IntPtr)(on ? x | 0x20 : x & ~0x20));
        }

        protected override void Dispose(bool disposing) { if (disposing) back.Dispose(); base.Dispose(disposing); }
    }

    // ---------- Родное меню Windows для файла ----------
    static class ShellMenu
    {
        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellFolder
        {
            void ParseDisplayName();
            [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IEnumIDList list);
            void BindToObject(); void BindToStorage(); void CompareIDs(); void CreateViewObject(); void GetAttributesOf();
            [PreserveSig] int GetUIObjectOf(IntPtr hwnd, uint n, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] items, ref Guid iid, IntPtr res, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            [PreserveSig] int GetDisplayNameOf(IntPtr item, uint flags, IntPtr strret);
        }
        [ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumIDList { [PreserveSig] int Next(uint n, out IntPtr item, out uint got); }
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrRetToBuf(IntPtr strret, IntPtr item, StringBuilder buf, uint n);
        [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
            [PreserveSig] int InvokeCommand(ref Invoke i);
            [PreserveSig] int GetCommandString(IntPtr id, uint t, IntPtr r, IntPtr s, uint n);
        }
        [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu2
        {
            [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
            [PreserveSig] int InvokeCommand(ref Invoke i);
            [PreserveSig] int GetCommandString(IntPtr id, uint t, IntPtr r, IntPtr s, uint n);
            [PreserveSig] int HandleMenuMsg(uint m, IntPtr w, IntPtr l);
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Invoke { public int Size, Mask; public IntPtr Hwnd, Verb, Params, Dir; public int Show, HotKey; public IntPtr Icon; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string p, IntPtr bc, out IntPtr pidl, uint a, out uint b);
        [DllImport("shell32.dll")] static extern int SHBindToParent(IntPtr pidl, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object folder, out IntPtr child);
        [DllImport("shell32.dll")] static extern int SHCreateShellItemArrayFromIDLists(uint n, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, out IShellItemArray a);
        [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemArray { [PreserveSig] int BindToHandler(IntPtr bc, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [DllImport("shell32.dll")] static extern int SHGetDesktopFolder([MarshalAs(UnmanagedType.IUnknown)] out object folder);
        static IContextMenu2 active;

        public static void Message(int m, IntPtr w, IntPtr l) { if (active != null) active.HandleMenuMsg((uint)m, w, l); }

        // Меню проводника для файлов и, внизу, пункты самих «Полок».
        // verb получает название команды и возвращает true, если выполнил её сам. texts — только построить (для проверки)
        public static void Show(IntPtr hwnd, string[] paths, ContextMenu extra, Func<string, bool> verb, List<string> texts = null)
        {
            const int Own = 0x7000;
            IntPtr menu = IntPtr.Zero;
            var pidls = new List<IntPtr>();
            object folder = null, o = null; IShellItemArray array = null;
            Action run = null;
            try
            {
                foreach (string p in paths) { IntPtr id1; uint x; if (SHParseDisplayName(p, IntPtr.Zero, out id1, 0, out x) == 0) pidls.Add(id1); }
                Guid f = typeof(IShellFolder).GUID, c = typeof(IContextMenu).GUID, h = new Guid("3981E225-F559-11D3-8E3A-00C04F6837D5");
                if (pidls.Count == 1)
                {
                    IntPtr child;
                    if (SHBindToParent(pidls[0], ref f, out folder, out child) == 0) ((IShellFolder)folder).GetUIObjectOf(hwnd, 1, new[] { child }, ref c, IntPtr.Zero, out o);
                }
                else if (pidls.Count > 1)
                {
                    if (SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out array) == 0) array.BindToHandler(IntPtr.Zero, ref h, ref c, out o);
                    if (o == null) o = FromDesktop(hwnd, paths, ref c, out folder);
                }
                var cm = o as IContextMenu;
                menu = NativeMenu.CreatePopupMenu();
                uint flags = (WF.Control.ModifierKeys & WF.Keys.Shift) != 0 ? 0x100u : 0;
                if (paths.Length == 1 && !Shell.IsVirtual(paths[0])) flags |= 0x10; // «Переименовать»
                int n = cm == null ? 0 : cm.QueryContextMenu(menu, 0, 1, Own - 1, flags);
                var acts = new List<Action>();
                if (extra.Items.Count > 0)
                {
                    if (n > 0) NativeMenu.Separator(menu);
                    NativeMenu.Fill(menu, extra.Items, acts, Own);
                }
                if (texts != null) { NativeMenu.Texts(menu, texts, ""); return; }
                active = o as IContextMenu2;
                int id = NativeMenu.Track(menu, hwnd);
                if (id >= Own) run = acts[id - Own];
                else if (id > 0 && !verb(Verb(cm, id - 1)))
                {
                    var i = new Invoke { Hwnd = hwnd, Verb = (IntPtr)(id - 1), Show = 1 };
                    i.Size = Marshal.SizeOf(i);
                    cm.InvokeCommand(ref i);
                }
            }
            catch (Exception ex) { App.Log(ex); }
            finally
            {
                active = null;
                if (menu != IntPtr.Zero) NativeMenu.DestroyMenu(menu);
                foreach (IntPtr p in pidls) Marshal.FreeCoTaskMem(p);
                if (o != null) Marshal.ReleaseComObject(o);
                if (folder != null) Marshal.ReleaseComObject(folder);
                if (array != null) Marshal.ReleaseComObject(array);
            }
            if (run != null) run();
        }

        // Личный и общий рабочий стол для Windows — одна папка. Файлы из обоих мест можно объединить, только взяв их из неё
        public static object FromDesktop(IntPtr hwnd, string[] paths, ref Guid iid, out object folder)
        {
            object o = null; IEnumIDList list = null;
            var found = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase); // путь → элемент папки
            IntPtr ret = Marshal.AllocHGlobal(1024);
            if (SHGetDesktopFolder(out folder) != 0) return null;
            var desk = (IShellFolder)folder;
            try
            {
                if (desk.EnumObjects(IntPtr.Zero, 0x20 | 0x40 | 0x80, out list) != 0 || list == null) return null;
                IntPtr item; uint got;
                while (list.Next(1, out item, out got) == 0 && got == 1)
                {
                    var b = new StringBuilder(1024); string name = "";
                    if (desk.GetDisplayNameOf(item, 0x8000, ret) == 0 && StrRetToBuf(ret, item, b, 1024) == 0) name = b.ToString();
                    if (name != "" && !found.ContainsKey(name)) found[name] = item; else Marshal.FreeCoTaskMem(item);
                }
                if (paths.All(found.ContainsKey)) desk.GetUIObjectOf(hwnd, (uint)paths.Length, paths.Select(p => found[p]).ToArray(), ref iid, IntPtr.Zero, out o);
                return o;
            }
            finally
            {
                Marshal.FreeHGlobal(ret);
                foreach (IntPtr p in found.Values) Marshal.FreeCoTaskMem(p);
                if (list != null) Marshal.ReleaseComObject(list);
            }
        }

        static string Verb(IContextMenu cm, int id)
        {
            IntPtr b = Marshal.AllocHGlobal(520);
            try
            {
                Marshal.WriteInt16(b, 0);
                return cm.GetCommandString((IntPtr)id, 4, IntPtr.Zero, b, 260) == 0 ? (Marshal.PtrToStringUni(b) ?? "").ToLowerInvariant() : "";
            }
            catch { return ""; }
            finally { Marshal.FreeHGlobal(b); }
        }
    }

    // ---------- Свои меню в системном виде ----------
    static class NativeMenu
    {
        [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr m, uint f, IntPtr id, string s);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr m, uint f, int x, int y, IntPtr h, IntPtr p);
        [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr m);
        [DllImport("user32.dll")] static extern IntPtr GetSubMenu(IntPtr m, int i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMenuString(IntPtr m, uint i, StringBuilder s, int n, uint f);
        [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int m);
        [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();

        public static void Separator(IntPtr m) { AppendMenu(m, 0x800, IntPtr.Zero, null); }

        public static void Fill(IntPtr m, ItemCollection items, List<Action> acts, int first)
        {
            foreach (object o in items)
            {
                var i = o as MenuItem;
                if (i == null) { Separator(m); continue; }
                string text = ((string)i.Header).Replace("__", "_").Replace("&", "&&");
                uint f = (i.IsChecked ? 8u : 0) | (i.IsEnabled ? 0u : 1);
                if (i.Items.Count > 0)
                {
                    IntPtr sub = CreatePopupMenu();
                    Fill(sub, i.Items, acts, first);
                    AppendMenu(m, f | 0x10, sub, text);
                }
                else { AppendMenu(m, f, (IntPtr)(first + acts.Count), text); acts.Add(delegate { i.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, i)); }); }
            }
        }

        static void Fill(IntPtr m, WF.ToolStripItemCollection items, List<Action> acts)
        {
            foreach (WF.ToolStripItem o in items)
            {
                var i = o as WF.ToolStripMenuItem;
                if (i == null) { Separator(m); continue; }
                string text = i.Text + (string.IsNullOrEmpty(i.ShortcutKeyDisplayString) ? "" : "\t" + i.ShortcutKeyDisplayString);
                uint f = (i.Checked ? 8u : 0) | (i.Enabled ? 0u : 1);
                if (i.DropDownItems.Count > 0)
                {
                    IntPtr sub = CreatePopupMenu();
                    Fill(sub, i.DropDownItems, acts);
                    AppendMenu(m, f | 0x10, sub, text);
                }
                else { AppendMenu(m, f, (IntPtr)(1 + acts.Count), text); acts.Add(i.PerformClick); }
            }
        }

        public static void Show(IntPtr hwnd, ContextMenu m)
        {
            var acts = new List<Action>(); IntPtr h = CreatePopupMenu();
            Fill(h, m.Items, acts, 1); Run(h, hwnd, acts);
        }

        public static void Show(IntPtr hwnd, WF.ToolStripItemCollection m)
        {
            var acts = new List<Action>(); IntPtr h = CreatePopupMenu();
            Fill(h, m, acts); Run(h, hwnd, acts);
        }

        static void Run(IntPtr menu, IntPtr hwnd, List<Action> acts)
        {
            int id;
            try { id = Track(menu, hwnd); } finally { DestroyMenu(menu); }
            if (id > 0) acts[id - 1]();
        }

        // Показывает меню у курсора и возвращает номер выбранного пункта
        public static int Track(IntPtr menu, IntPtr hwnd)
        {
            try { SetPreferredAppMode(1); FlushMenuThemes(); } catch (EntryPointNotFoundException) { } // тёмное меню, если в Windows тёмная тема
            Native2.SetForegroundWindow(hwnd);
            Native.POINT p; Native.GetCursorPos(out p);
            int id = TrackPopupMenuEx(menu, 0x102, p.X, p.Y, hwnd, IntPtr.Zero);
            Native2.PostMessage(hwnd, 0, IntPtr.Zero, IntPtr.Zero);
            return id;
        }

        public static void Texts(IntPtr m, List<string> to, string indent)
        {
            for (int i = 0; i < GetMenuItemCount(m); i++)
            {
                var s = new StringBuilder(200); GetMenuString(m, (uint)i, s, 200, 0x400);
                if (s.Length > 0) to.Add(indent + s.ToString().Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&"));
                IntPtr sub = GetSubMenu(m, i);
                if (sub != IntPtr.Zero) Texts(sub, to, indent + "> ");
            }
        }
    }

    // ---------- Правила ----------
    static class Rules
    {
        public static readonly string[][] Kinds =
        {
            new[] { "ext", "Расширение (через пробел)" }, new[] { "name", "Имя содержит" }, new[] { "target", "Ярлык ведёт в" },
            new[] { "newer", "Новее, дней" }, new[] { "bigger", "Больше, МБ" }, new[] { "folder", "Это папка" }, new[] { "exact", "Имя точно равно" },
            new[] { "starts", "Имя начинается с" }, new[] { "ends", "Имя кончается на" }, new[] { "hours", "Создан в часы (9-18)" }, new[] { "days", "Создан в дни (пн вт)" }
        };

        public static bool Match(Rule r, string path)
        {
            string v = (r.Value ?? "").Trim();
            double n;
            try
            {
                switch (r.Kind)
                {
                    case "folder": return Directory.Exists(path);
                    case "ext":
                        string e = Path.GetExtension(path).TrimStart('.');
                        return e != "" && !Directory.Exists(path) && v.Split(' ', ',', ';').Any(x => Shell.Same(x.Trim().TrimStart('*').TrimStart('.'), e));
                    case "name": return v != "" && Shell.Has(path, v);
                    case "exact": return Same(v, path);
                    case "starts": return v != "" && Shell.Label(path).StartsWith(v, StringComparison.CurrentCultureIgnoreCase);
                    case "ends": return v != "" && (Shell.Label(path).EndsWith(v, StringComparison.CurrentCultureIgnoreCase) || Path.GetFileNameWithoutExtension(path).EndsWith(v, StringComparison.CurrentCultureIgnoreCase));
                    case "hours":
                        string[] h = v.Split('-'); double from, to;
                        if (h.Length != 2 || !Num(h[0].Trim(), out from) || !Num(h[1].Trim(), out to)) return false;
                        double at = File.GetCreationTime(path).TimeOfDay.TotalHours;
                        return from <= to ? at >= from && at < to : at >= from || at < to; // 22-6 — через полночь
                    case "days":
                        string day = Days[(int)File.GetCreationTime(path).DayOfWeek];
                        return v.ToLowerInvariant().Split(' ', ',', ';').Any(x => x.Length >= 2 && x.StartsWith(day));
                    case "target": return v != "" && Target(path).IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0;
                    case "newer": return Num(v, out n) && File.GetLastWriteTime(path) > DateTime.Now.AddDays(-n);
                    case "bigger": return Num(v, out n) && File.Exists(path) && new FileInfo(path).Length > n * 1048576;
                }
            }
            catch (Exception ex) { App.Log(ex); }
            return false;
        }

        static readonly string[] Days = { "вс", "пн", "вт", "ср", "чт", "пт", "сб" };
        static bool Same(string v, string path) { return Shell.Same(v, Shell.Label(path)) || Shell.Same(v, Path.GetFileName(path)); }

        static bool Num(string v, out double n)
        {
            return double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out n);
        }

        static string Target(string path)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            if (e == ".url") return File.ReadAllText(path);
            if (e != ".lnk") return "";
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            return (string)sh.CreateShortcut(path).TargetPath ?? "";
        }
    }

    class RulesWindow : Window
    {
        readonly StackPanel rows = new StackPanel();
        readonly App app;

        public RulesWindow(App app)
        {
            this.app = app;
            Title = "Полки: правила"; Width = 640; Height = 420; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var d = new DockPanel { Margin = new Thickness(14) };
            var top = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), Text = "Новый файл на рабочем столе попадёт на полку по первому подходящему правилу. Если ни одно не подошло, работает обычная раскладка по типам." };
            DockPanel.SetDock(top, Dock.Top); d.Children.Add(top);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(bar, Dock.Bottom); d.Children.Add(bar);
            Btn(bar, "Добавить правило", delegate { Row(new Rule()); });
            Btn(bar, "Сохранить", delegate { Store(); Close(); });
            Btn(bar, "Сохранить и разложить сейчас", delegate { Store(); app.ApplyRules(); Close(); });
            d.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = d;
            foreach (Rule r in app.Cfg.Rules) Row(r);
            if (app.Cfg.Rules.Count == 0) Row(new Rule());
        }

        static Button Btn(Panel p, string t, Action a)
        {
            var b = new Button { Content = t, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0) };
            b.Click += delegate { a(); };
            p.Children.Add(b);
            return b;
        }

        void Row(Rule r)
        {
            var g = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var kind = new ComboBox { Width = 180 };
            foreach (string[] k in Rules.Kinds) kind.Items.Add(new ComboBoxItem { Content = k[1], Tag = k[0], IsSelected = k[0] == r.Kind });
            var val = new TextBox { Width = 170, Text = r.Value, Margin = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
            var zone = new ComboBox { Width = 150 };
            foreach (Zone z in app.Cfg.Zones.Where(q => q.Holds())) zone.Items.Add(new ComboBoxItem { Content = z.Title, Tag = z.Id, IsSelected = z.Id == r.ZoneId });
            if (zone.SelectedItem == null && zone.Items.Count > 0) zone.SelectedIndex = 0;
            g.Children.Add(kind); g.Children.Add(val); g.Children.Add(zone);
            Btn(g, "\u2191", delegate { int i = rows.Children.IndexOf(g); if (i > 0) { rows.Children.RemoveAt(i); rows.Children.Insert(i - 1, g); } });
            Btn(g, "\u2715", delegate { rows.Children.Remove(g); });
            rows.Children.Add(g);
        }

        void Store()
        {
            app.Cfg.Rules = rows.Children.Cast<StackPanel>().Where(g => ((ComboBox)g.Children[2]).SelectedItem != null).Select(g => new Rule
            {
                Kind = (string)((ComboBoxItem)((ComboBox)g.Children[0]).SelectedItem).Tag,
                Value = ((TextBox)g.Children[1]).Text.Trim(),
                ZoneId = (string)((ComboBoxItem)((ComboBox)g.Children[2]).SelectedItem).Tag
            }).Where(r => r.Kind == "folder" || r.Value != "").ToList();
            app.Save();
        }
    }

    // ---------- Точки страниц ----------
    class PageDots : Window
    {
        readonly StackPanel p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

        public PageDots()
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false;
            ResizeMode = ResizeMode.NoResize; Width = 220; Height = 20; MinHeight = 1; Content = p; Title = "Страницы";
            SourceInitialized += delegate
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                Native.SetLong(h, -20, (IntPtr)((Native.GetLong(h, -20) | 0x80) & ~0x40000));
                IntPtr progman = Native.FindWindow("Progman", null);
                if (progman != IntPtr.Zero) Native.SetLong(h, -8, progman);
                System.Windows.Interop.HwndSource.FromHwnd(h).AddHook(Bottom);
                Native.SetWindowPos(h, (IntPtr)1, 0, 0, 0, 0, 0x13);
            };
        }

        static IntPtr Bottom(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != 0x46) return IntPtr.Zero;
            var p = (Native.WINDOWPOS)Marshal.PtrToStructure(l, typeof(Native.WINDOWPOS));
            if ((p.flags & 4) == 0) { p.after = (IntPtr)1; Marshal.StructureToPtr(p, l, false); }
            return IntPtr.Zero;
        }

        public void Update(int page, int pages, Action<int> go)
        {
            p.Children.Clear();
            for (int i = 1; i <= pages; i++)
            {
                int n = i;
                var d = new Border { Width = i == page ? 22 : 9, Height = 9, CornerRadius = new CornerRadius(4.5), Background = Brushes.White, Opacity = i == page ? 0.9 : 0.4, Margin = new Thickness(4, 5, 4, 5), Cursor = Cursors.Hand, ToolTip = "Страница " + n };
                d.MouseLeftButtonUp += delegate { go(n); };
                p.Children.Add(d);
            }
            Rect wa = App.WorkArea(0, 0);
            Left = wa.Left + (wa.Width - Width) / 2; Top = wa.Bottom - 26;
        }
    }

    // ---------- Настройки ----------
    class SettingsWindow : Window
    {
        readonly StackPanel p = new StackPanel { Margin = new Thickness(18, 12, 18, 18) };

        public SettingsWindow(App app)
        {
            Config c = app.Cfg;
            Title = "Полки " + App.Version + ": настройки"; Width = 520; Height = 780; MaxHeight = SystemParameters.WorkArea.Height; MinWidth = 440;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            // «Сохранить» всегда на виду, прокручивается только список
            var all = new DockPanel();
            var bar = new Border { BorderBrush = SystemColors.ControlLightBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(18, 10, 18, 12) };
            var line = new DockPanel(); bar.Child = line; DockPanel.SetDock(bar, Dock.Bottom);
            all.Children.Add(bar); all.Children.Add(new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = all;

            Head("Общее");
            var hide = Check("Скрывать обычные значки, пока программа работает", c.HideIcons);
            var auto = Check("Запускать вместе с Windows (включается сразу)", Autostart.On());
            // Windows спрашивает разрешение при каждом входе: строка исчезает, как только пометку сняли
            var web = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(20, -3, 0, 7), Foreground = Brushes.Firebrick, Visibility = Visibility.Collapsed };
            web.Inlines.Add("При каждом входе Windows будет спрашивать разрешение. ");
            var how = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Как отключить")); how.Click += delegate { app.TellMark(WebMark.Exe, true); };
            web.Inlines.Add(how); p.Children.Add(web);
            Action warn = delegate { web.Visibility = Autostart.On() && WebMark.On(WebMark.Exe) ? Visibility.Visible : Visibility.Collapsed; };
            warn(); Activated += delegate { warn(); };
            auto.Click += delegate
            {
                try { if (On(auto) != Autostart.On()) Autostart.Set(On(auto)); } catch (Exception ex) { App.Log(ex); }
                if (On(auto) == Autostart.On()) { app.TellMark(WebMark.Exe, true); warn(); return; }
                auto.IsChecked = Autostart.On();
                MessageBox.Show(this, "Windows не дала изменить автозапуск. Возможно, его защищает антивирус.", "Полки");
            };
            p.Children.Add(new TextBlock { Text = c.LastAuto == "" ? "Сама при входе ещё не открывалась" : "Последний раз открылась сама " + c.LastAuto, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Opacity = 0.65, Margin = new Thickness(20, -3, 0, 7) });
            var one = Check("Открывать одним щелчком", c.SingleClick);
            var quick = Check("Двойной щелчок по пустому рабочему столу прячет всё", c.QuickHide);
            var draw = Check("Alt + протяжка рисует полку, Ctrl + Alt + протяжка выделяет несколько", c.DrawZones);
            var dots = Check("Точки страниц внизу экрана", c.PageDots);
            var snapd = Check("Ежедневный снимок раскладки (хранятся последние 7)", c.AutoSnapshot);

            Head("Полки");
            var roll = Combo("Свёрнутую полку раскрывать", c.HoverExpand ? "hover" : c.ClickExpand ? "click" : "manual", "hover", "при наведении", "click", "по щелчку на заголовке", "manual", "только двойным щелчком");
            var dock = Check("Сворачивать полку, прижатую к верхнему или нижнему краю", c.DockRoll);
            var lockd = Check("Закрепить все полки на месте", c.Locked);
            var snap = Check("Притягивать полки друг к другу и к краям", c.Snap);
            var gap = Combo("Отступ при притягивании", c.Gap.ToString(), "0", "вплотную", "4", "4 пикселя", "8", "8 пикселей", "16", "16 пикселей", "24", "24 пикселя");
            var fit = Check("Подгонять размер под целое число значков", c.FitIcons);
            var nav = Check("Открывать вложенные папки прямо на полке", c.PortalNav);
            var root = Check("Возвращаться к исходной папке, когда курсор ушёл", c.PortalRoot);
            var nd = Check("Новые полки — только на том виртуальном столе, где созданы", c.NewOnDesk);
            var pf = Check("Строка поиска, когда полки показаны поверх окон", c.PeekFind);
            var theme = Combo("Тема", c.Theme, "dark", "тёмная", "light", "светлая", "auto", "как в Windows");

            Head("Приватность");
            var priv = Check("Приватный режим для всех полок", c.Private);
            var m2 = Check("прятать значки", (c.Mask & 2) != 0, 20);
            var m1 = Check("прятать подписи", (c.Mask & 1) != 0, 20);
            var m4 = Check("прятать названия полок", (c.Mask & 4) != 0, 20);
            var rev = Combo("Показывать содержимое", c.Reveal, "hover", "под курсором", "desktop", "когда активен рабочий стол", "never", "никогда");
            var cap = Check("Не показывать полки на записи и демонстрации экрана", c.NoCapture);

            Head("Горячие клавиши");
            var k1 = Key("Скрыть или показать полки", c.KeyHide);
            var k2 = Key("Показать поверх окон", c.KeyPeek);
            var k3 = Key("Следующая страница", c.KeyNext);
            var k4 = Key("Предыдущая страница", c.KeyPrev);
            var err = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6), Text = app.KeyErrors };
            err.Margin = new Thickness(0, 0, 12, 0); err.VerticalAlignment = VerticalAlignment.Center;
            var ok = new Button { Content = "Сохранить", Padding = new Thickness(18, 5, 18, 5), HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };
            ok.Click += delegate
            {
                c.HideIcons = On(hide); c.SingleClick = On(one); c.QuickHide = On(quick); c.DrawZones = On(draw); c.PageDots = On(dots); c.AutoSnapshot = On(snapd);
                c.HoverExpand = Val(roll) == "hover"; c.ClickExpand = Val(roll) == "click"; c.DockRoll = On(dock); c.Locked = On(lockd);
                c.Snap = On(snap); c.Gap = int.Parse(Val(gap)); c.FitIcons = On(fit); c.PortalNav = On(nav); c.PortalRoot = On(root); c.PeekFind = On(pf); c.NewOnDesk = On(nd); c.Theme = Val(theme);
                c.Private = On(priv); c.Mask = (On(m1) ? 1 : 0) | (On(m2) ? 2 : 0) | (On(m4) ? 4 : 0); c.Reveal = Val(rev); c.NoCapture = On(cap);
                c.KeyHide = k1.Text; c.KeyPeek = k2.Text; c.KeyNext = k3.Text; c.KeyPrev = k4.Text;
                app.ApplySettings(); app.Save();
                foreach (ZoneWindow w in app.Shelves) w.Fill();
                err.Text = app.KeyErrors;
                if (app.KeyErrors == "") Close();
            };
            DockPanel.SetDock(ok, Dock.Right); line.Children.Add(ok); line.Children.Add(err);
        }

        static bool On(CheckBox b) { return b.IsChecked == true; }
        static string Val(ComboBox b) { return (string)((ComboBoxItem)b.SelectedItem).Tag; }

        void Head(string t) { p.Children.Add(new TextBlock { Text = t, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 8) }); }

        CheckBox Check(string t, bool on, double indent = 0)
        {
            var b = new CheckBox { Content = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Margin = new Thickness(indent, 0, 0, 7) };
            p.Children.Add(b); return b;
        }

        // пары: значение, подпись
        ComboBox Combo(string t, string value, params string[] items)
        {
            var d = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var b = new ComboBox { Width = 210 };
            for (int i = 0; i < items.Length; i += 2) b.Items.Add(new ComboBoxItem { Tag = items[i], Content = items[i + 1], IsSelected = items[i] == value });
            if (b.SelectedItem == null) { b.Items.Add(new ComboBoxItem { Tag = value, Content = value, IsSelected = true }); }
            DockPanel.SetDock(b, Dock.Right);
            d.Children.Add(b); d.Children.Add(new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(d); return b;
        }
        TextBox Key(string t, string v)
        {
            var d = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var b = new TextBox { Text = v, Width = 170, IsReadOnly = true, ToolTip = "Щёлкните и нажмите сочетание. Backspace — отключить." };
            DockPanel.SetDock(b, Dock.Right);
            b.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                Key k = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
                if (k == System.Windows.Input.Key.Tab) return;
                e.Handled = true;
                if (k == System.Windows.Input.Key.Back) { b.Text = ""; return; }
                string n = k.ToString();
                ModifierKeys m = Keyboard.Modifiers;
                if (n.Contains("Ctrl") || n.Contains("Alt") || n.Contains("Shift") || n.Contains("Win") || m == ModifierKeys.None) return;
                b.Text = (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (m.HasFlag(ModifierKeys.Windows) ? "Win+" : "") + n;
            };
            d.Children.Add(b); d.Children.Add(new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(d); return b;
        }
    }
}
