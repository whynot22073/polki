using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace Polki
{
    // ---------- Пометка «из интернета» ----------
    // Windows ставит её на скачанные файлы и при каждом входе спрашивает, можно ли открыть программу без цифровой подписи.
    // Сами пометку не снимаем: показываем, где это сделать, решает человек.
    static class WebMark
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr template);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ExecInfo
        {
            public int Size; public uint Mask; public IntPtr Owner; public string Verb, File, Params, Dir; public int Show; public IntPtr App, Ids;
            public string Class; public IntPtr Key; public uint HotKey; public IntPtr Icon, Process;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ShellExecuteEx(ref ExecInfo i);

        public static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        // Есть ли на файле пометка, из-за которой Windows спрашивает разрешение (зона 3 — интернет, 4 — опасные сайты)
        public static bool On(string file)
        {
            try
            {
                using (SafeFileHandle h = CreateFile(file + ":Zone.Identifier", 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    using (var r = new StreamReader(new FileStream(h, FileAccess.Read)))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                        {
                            int z;
                            if (line.Trim().StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) && int.TryParse(line.Trim().Substring(7), out z)) return z >= 3;
                        }
                    }
                }
            }
            catch (Exception ex) { App.Log(ex); }
            return false;
        }

        // Окно свойств файла, то же самое, что в проводнике
        public static void Properties(IntPtr owner, string file)
        {
            var i = new ExecInfo { Mask = 0xC, Owner = owner, Verb = "properties", File = file, Show = 5 };
            i.Size = Marshal.SizeOf(i);
            if (!ShellExecuteEx(ref i)) Shell.Reveal(file);
        }
    }

    // ---------- Подсказка, как снять пометку ----------
    class MarkWindow : Window
    {
        readonly string file;
        readonly TextBlock text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20 };
        readonly Button go, close;
        readonly DispatcherTimer look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };

        public MarkWindow(string file)
        {
            this.file = file;
            Title = "Полки: остался один шаг"; Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var p = new StackPanel { Margin = new Thickness(20, 16, 20, 16) }; Content = p;
            text.Text = "При каждом входе Windows будет спрашивать, можно ли открыть «Полки»: файл скачан из интернета. Пока не ответите, полки не появятся.\n\nЧтобы больше не спрашивала:\n1. Нажмите «Открыть свойства файла».\n2. Внизу поставьте галочку «Разблокировать» (Unblock).\n3. Нажмите «ОК».";
            p.Children.Add(text);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) }; p.Children.Add(bar);
            close = new Button { Content = "Позже", Padding = new Thickness(14, 5, 14, 5), IsCancel = true };
            go = new Button { Content = "Открыть свойства файла", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
            close.Click += delegate { Close(); };
            go.Click += delegate { WebMark.Properties(new WindowInteropHelper(this).Handle, file); };
            bar.Children.Add(close); bar.Children.Add(go);
            look.Tick += delegate { Check(); }; look.Start();
            Closed += delegate { look.Stop(); };
        }

        void Check()
        {
            if (WebMark.On(file)) return;
            look.Stop();
            text.Text = "Готово. Windows больше не будет спрашивать, полки откроются сами.";
            go.Visibility = Visibility.Collapsed; close.Content = "Закрыть"; close.IsDefault = true;
        }
    }
}
