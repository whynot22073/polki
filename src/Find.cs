using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Polki
{
    // Условия поиска. Пустое слово подходит, если задано что-нибудь ещё
    class Cond
    {
        public string Text = "", Kind = "";
        public int Days, MinMB;
        public Func<string, bool> Also; // вместо слов: готовая проверка имени
        Func<string, bool> name;

        public static Cond Of(Zone z) { return new Cond { Text = z.Find ?? "", Kind = z.Kind ?? "", Days = z.Days, MinMB = z.MinMB }; }

        public bool Empty { get { return Text.Trim() == "" && Kind == "" && Days == 0 && MinMB == 0; } }

        // Проверка по одному имени, без обращения к диску
        public bool Name(string n, bool dir)
        {
            if (name == null) name = Also ?? (Text.Trim() == "" ? (Empty ? (Func<string, bool>)(s => false) : s => true) : Finder.Query(Text));
            return name(n) && (Kind == "" || Finder.Is(Kind, n, dir));
        }

        public bool Match(FileSystemInfo i)
        {
            var f = i as FileInfo;
            if (!Name(i.Name, f == null)) return false;
            if (MinMB > 0 && (f == null || f.Length < MinMB * 1048576L)) return false;
            return Days == 0 || When(i) > DateTime.Now.AddDays(-Days);
        }

        // У скачанного файла дата изменения бывает старой, поэтому берём более позднюю из двух
        public static DateTime When(FileSystemInfo i) { return i.CreationTime > i.LastWriteTime ? i.CreationTime : i.LastWriteTime; }

        // Название для полки: «Документы за 7 дней», «договор», «Файлы больше 1 ГБ»
        public string Title(string where)
        {
            string[] k = Finder.Kinds.FirstOrDefault(x => x[0] == Kind);
            string s = Text.Trim() != "" ? Text.Trim() : k != null && Kind != "" ? k[1] : string.IsNullOrEmpty(where) ? "Файлы" : Shell.Label(where);
            if (Days > 0) s += Days == 1 ? " за сутки" : Days == 30 ? " за месяц" : Days == 365 ? " за год" : " за " + Days + " дней";
            if (MinMB > 0) s += " больше " + (MinMB >= 1024 ? MinMB / 1024 + " ГБ" : MinMB + " МБ");
            return s;
        }
    }

    // Полка-поиск: показывает файлы и папки, которые подходят под условия
    static class Finder
    {
        public static readonly string[][] Kinds =
        {
            new[] { "", "файлы и папки", "" }, new[] { "folders", "Папки", "" },
            new[] { "docs", "Документы", " doc docx docm rtf odt pdf txt md xls xlsx xlsm csv ods ppt pptx odp epub djvu " },
            new[] { "images", "Картинки", " jpg jpeg png gif bmp webp svg psd tif tiff heic avif ico raw cr2 nef ai " },
            new[] { "video", "Видео", " mp4 mkv avi mov webm wmv m4v mpg mpeg ts flv " },
            new[] { "music", "Музыка", " mp3 wav flac ogg m4a aac wma opus " },
            new[] { "archives", "Архивы", " zip rar 7z tar gz bz2 xz iso cab " },
            new[] { "apps", "Программы и ярлыки", " exe msi msix lnk url bat cmd appref-ms " }
        };

        public static bool Is(string kind, string name, bool dir)
        {
            if (kind == "folders" || dir) return dir && kind == "folders";
            string[] k = Kinds.FirstOrDefault(x => x[0] == kind);
            return k != null && k[2].Contains(" " + Path.GetExtension(name).TrimStart('.').ToLowerInvariant() + " ");
        }

        public const int Shown = 500, Most = 20000;

        // Слова через пробел должны быть в имени все, запятая разделяет варианты, * и ? — как в проводнике
        public static Func<string, bool> Query(string q)
        {
            List<Func<string, bool>> any = (q ?? "").Split(',', ';').Where(p => p.Trim() != "").Select(p => Words(p)).ToList();
            return name => any.Any(all => all(name));
        }

        // В имени должны быть все слова
        public static Func<string, bool> Words(string q)
        {
            Func<string, bool>[] all = q.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(w => Word(w)).ToArray();
            return name => all.Length > 0 && all.All(w => w(name));
        }

        // То же, набранное в другой раскладке клавиатуры: «ыеуфь» — это steam
        const string En = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.", Ru = "ёйцукенгшщзхъфывапролджэячсмитьбю";
        public static string Swap(string q)
        {
            return new string(q.ToLowerInvariant().Select(c => { int e = En.IndexOf(c), r = Ru.IndexOf(c); return r >= 0 ? En[r] : e >= 0 ? Ru[e] : c; }).ToArray());
        }

        static Func<string, bool> Word(string w)
        {
            if (w.IndexOfAny(new[] { '*', '?' }) < 0) return n => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0;
            var r = new Regex("^" + Regex.Escape(w).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
            return n => r.IsMatch(n);
        }

        // Пустое место поиска означает личные папки пользователя
        public static List<string> Roots(string where)
        {
            if (!string.IsNullOrEmpty(where)) return new List<string> { where };
            var l = new List<string>();
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory,
                Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos })
                l.Add(Environment.GetFolderPath(f));
            l.Add(Downloads());
            l = l.Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return l.Where(p => !l.Any(o => o != p && p.StartsWith(o.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))).ToList(); // вложенные обойдём вместе с внешними
        }

        public static List<Entry> Scan(string where, string q, Func<bool> stale) { return Scan(where, new Cond { Text = q }, stale); }

        // Сетевая папка может не отвечать; второй раз подряд ждать её не будем
        public static void Reach(string dir)
        {
            if (Net.Dead(dir)) throw new DirectoryNotFoundException(dir);
            var time = System.Diagnostics.Stopwatch.StartNew();
            if (Directory.Exists(dir)) return;
            Net.Failed(dir, time.ElapsedMilliseconds);
            throw new DirectoryNotFoundException(dir);
        }

        public static List<Entry> Scan(string where, Cond q, Func<bool> stale)
        {
            if (!string.IsNullOrEmpty(where)) Reach(where);
            var found = new List<Entry>();
            var queue = new Queue<DirectoryInfo>(Roots(where).Select(p => new DirectoryInfo(p)));
            while (queue.Count > 0 && found.Count < Most && !stale())
            {
                try
                {
                    foreach (FileSystemInfo i in queue.Dequeue().EnumerateFileSystemInfos())
                    {
                        FileAttributes a = i.Attributes;
                        if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (q.Match(i)) found.Add(q.Days > 0 ? new Entry(i) { Date = Cond.When(i) } : new Entry(i));
                        var d = i as DirectoryInfo;
                        if (d != null && ((a & FileAttributes.ReparsePoint) == 0 || !IsLink(i.FullName))) queue.Enqueue(d);
                    }
                }
                catch (Exception) { } // папка закрыта или исчезла — ищем дальше
            }
            return found;
        }

        // ---- система ----
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FindData
        {
            public uint Attr;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Used, Written;
            public uint SizeHigh, SizeLow, Tag, Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Short;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindFirstFile(string p, out FindData d);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        // Ссылка на другую папку (по ней поиск мог бы ходить кругами); папки облачных дисков ссылками не считаются
        public static bool IsLink(string p)
        {
            FindData d;
            IntPtr h = FindFirstFile(p, out d);
            if (h == (IntPtr)(-1)) return true;
            FindClose(h);
            return (d.Attr & 0x400) != 0 && (d.Tag & 0x20000000) != 0;
        }

        public static string Downloads()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr s;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out s) != 0) return null;
            string p = Marshal.PtrToStringUni(s);
            Marshal.FreeCoTaskMem(s);
            return p;
        }
    }
}
