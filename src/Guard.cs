using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Polki
{
    static class Program
    {
        [STAThread]
        static void Main(string[] argv)
        {
            if (argv.Length > 0 && argv[0] == "guard") { Guard.Run(argv); return; }
            Go(argv);
        }

        // Отдельно, чтобы сторож не загружал в память всё оформление
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Go(string[] argv) { App.Start(argv); }
    }

    // ---------- Сторож: маленькая вторая копия, которая ждёт завершения основной ----------
    // После сбоя (например, в чужом пункте меню проводника) открывает программу снова.
    // Если программу просто сняли в диспетчере задач, возвращает обычные значки рабочего стола.
    static class Guard
    {
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr h, IntPtr min, IntPtr max);

        const int Limit = 3; // больше сбоев за десять минут — дальше не пытаемся
        static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        static EventWaitHandle Mark(string own) { return new EventWaitHandle(false, EventResetMode.ManualReset, "Polki.IconsHidden" + own); }

        // Вызывает основная программа. data — папка настроек, если она не обычная
        public static void Begin(string own, string data, bool guarded)
        {
            try
            {
                DesktopIcons.Mark = Mark(own);
                if (guarded) return; // нас запустил сторож, он и следит
                Process.Start(new ProcessStartInfo(Exe, "guard " + Process.GetCurrentProcess().Id + " \"" + own + "\"" + (data == null ? "" : " \"" + data + "\"")) { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception ex) { App.Log(ex); }
        }

        public static void Run(string[] a)
        {
            string own = a[2], data = a.Length > 3 ? a[3] : null;
            IntPtr h = OpenProcess(0x00101000, false, int.Parse(a[1])); // ждать и узнать код завершения
            if (h == IntPtr.Zero) return;
            EventWaitHandle mark = Mark(own);
            var falls = new List<DateTime>();
            while (true)
            {
                SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
                WaitForSingleObject(h, 0xFFFFFFFF);
                uint code; GetExitCodeProcess(h, out code); CloseHandle(h);
                if (code == 0 || GetSystemMetrics(0x2000) != 0) return; // обычный выход или выключение компьютера
                falls.RemoveAll(t => t < DateTime.Now.AddMinutes(-10)); falls.Add(DateTime.Now);
                bool again = IsCrash(code) && falls.Count <= Limit;
                Note(data, "Программа закрылась с кодом 0x" + code.ToString("X8") + (again ? ", открываю снова" : IsCrash(code) ? ", сбои повторяются, больше не открываю" : ""));
                if (!again) { if (mark.WaitOne(0)) DesktopIcons.SetVisible(true); return; }
                Thread.Sleep(700);
                Process p = Process.Start(new ProcessStartInfo(Exe, (data == null ? "" : "--data \"" + data + "\" ") + "--guarded") { UseShellExecute = false });
                h = OpenProcess(0x00101000, false, p.Id);
                if (h == IntPtr.Zero) return;
            }
        }

        // Сбой, а не «снять задачу» (код 1) и не завершение сеанса
        public static bool IsCrash(uint c)
        {
            return c != 0xC000013A && c != 0xC0000142 && c != 0xC000026B
                && ((c & 0xF0000000) == 0xC0000000 || c == 0xE0434352 || (c & 0xFFFF0000) == 0x80130000 || c == 0x80000003);
        }

        static void Note(string data, string text)
        {
            try { File.AppendAllText(Path.Combine(data ?? Path.GetDirectoryName(Exe), "polki.log"), DateTime.Now + " " + text + "\r\n"); } catch { }
        }
    }

    // ---------- Сетевые папки, которые сейчас не отвечают ----------
    // Обращение к выключенному компьютеру висит около двадцати секунд, поэтому минуту его больше не трогаем
    static class Net
    {
        static readonly ConcurrentDictionary<string, DateTime> dead = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        static string Root(string p)
        {
            try
            {
                string r = Path.GetPathRoot(p);
                if (string.IsNullOrEmpty(r)) return null;
                return r.StartsWith("\\\\") || new DriveInfo(r).DriveType == DriveType.Network ? r : null;
            }
            catch { return null; }
        }

        public static bool Remote(string p) { return !Shell.IsVirtual(p) && Root(p) != null; }

        public static bool Dead(string p)
        {
            if (dead.IsEmpty) return false;
            string r = Root(p); DateTime till;
            return r != null && dead.TryGetValue(r, out till) && till > DateTime.UtcNow;
        }

        // Папка не нашлась, и ответа ждали долго
        public static void Failed(string p, long ms)
        {
            if (ms < 1500) return;
            string r = Root(p);
            if (r != null) dead[r] = DateTime.UtcNow.AddSeconds(60);
        }
    }
}
