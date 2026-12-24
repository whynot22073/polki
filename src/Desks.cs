using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Polki
{
    // ---------- Виртуальные столы Windows ----------
    // Список столов и текущий стол проводник держит в реестре; об изменениях сообщает система, опрашивать не нужно
    static class Desks
    {
        public class Desk { public string Id, Name; }

        const string Main = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
        public static string Branch = Main;

        // В Windows 10 текущий стол записан отдельно для каждого сеанса
        static string Session { get { return @"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\" + System.Diagnostics.Process.GetCurrentProcess().SessionId + @"\VirtualDesktops"; } }

        static byte[] Bytes(string branch, string value)
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(branch)) return k == null ? null : k.GetValue(value) as byte[]; }
            catch { return null; }
        }

        static string Id(byte[] b, int at) { var g = new byte[16]; Array.Copy(b, at, g, 0, 16); return new Guid(g).ToString("B").ToUpperInvariant(); }

        public static List<Desk> All()
        {
            var l = new List<Desk>();
            byte[] b = Bytes(Branch, "VirtualDesktopIDs");
            for (int i = 0; b != null && i + 16 <= b.Length; i += 16)
            {
                string id = Id(b, i), name = null;
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Branch + @"\Desktops\" + id)) if (k != null) name = k.GetValue("Name") as string; } catch { }
                l.Add(new Desk { Id = id, Name = string.IsNullOrEmpty(name) ? "Стол " + (l.Count + 1) : name });
            }
            return l;
        }

        // null — узнать не удалось
        public static string Current()
        {
            byte[] b = Bytes(Branch, "CurrentVirtualDesktop") ?? (Branch == Main ? Bytes(Session, "CurrentVirtualDesktop") : null);
            return b == null || b.Length < 16 ? null : Id(b, 0);
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegOpenKeyEx(IntPtr root, string path, int opt, int access, out IntPtr key);
        [DllImport("advapi32.dll")] static extern int RegNotifyChangeKeyValue(IntPtr key, bool deep, int what, IntPtr ev, bool async);

        // changed вызывается из отдельного потока, когда сменился стол или их список
        public static void Watch(Action changed)
        {
            var t = new Thread(delegate()
            {
                IntPtr key;
                string branch = Bytes(Branch, "CurrentVirtualDesktop") == null && Branch == Main ? Session : Branch;
                while (RegOpenKeyEx((IntPtr)unchecked((int)0x80000001), branch, 0, 0x20019, out key) != 0) Thread.Sleep(10000);
                string was = State();
                while (RegNotifyChangeKeyValue(key, true, 1 | 4, IntPtr.Zero, false) == 0) // поток спит, пока ничего не изменилось
                {
                    string now = State();
                    if (now == was) continue;
                    was = now; changed();
                }
            }) { IsBackground = true, Name = "desks" };
            t.Start();
        }

        static string State() { return Current() + "|" + string.Join("|", All().Select(d => d.Id + d.Name)); }
    }
}
