using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace GeekCleaner
{
    /// <summary>用户的设置，保存在程序旁边的 Data\settings.txt，每行一个“名称=值”。</summary>
    static class Prefs
    {
        static Dictionary<string, string> d;
        static string FilePath { get { return Path.Combine(Util.DataRoot, "settings.txt"); } }

        static Dictionary<string, string> All()
        {
            if (d != null) return d;
            var n = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                    foreach (string l in File.ReadAllLines(FilePath, Encoding.UTF8)) { int i = l.IndexOf('='); if (i > 0) n[l.Substring(0, i).Trim()] = l.Substring(i + 1).Trim(); }
            }
            catch { }
            return d = n;
        }

        public static string ForceLang;      // 自测用：不看设置，固定一种语言

        public static string Get(string key, string def) { string v; return All().TryGetValue(key, out v) && v.Length > 0 ? v : def; }

        public static void Set(string key, string value)
        {
            All()[key] = value;
            try
            {
                Directory.CreateDirectory(Util.DataRoot);
                File.WriteAllText(FilePath, string.Concat(d.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value + "\r\n")), Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>清除的内容保留多少天。只接受界面上提供的几个值，避免设置文件写错后提前删除备份。</summary>
        public static int KeepDays { get { string v = Get("keep", "7"); return v == "15" ? 15 : v == "30" ? 30 : 7; } }

        /// <summary>文字和界面放大的倍数。</summary>
        public static float Zoom { get { string v = Get("size", "100"); return v == "112" ? 1.12f : v == "125" ? 1.25f : 1f; } }

        public static bool Seen(string guide) { return Get("seen", "").Split(',').Contains(guide); }
        public static void MarkSeen(string guide, bool on)
        {
            var l = Get("seen", "").Split(',').Where(x => x.Length > 0 && x != guide).ToList();
            if (on) l.Add(guide);
            Set("seen", string.Join(",", l.ToArray()));
        }
    }

    /// <summary>
    /// 界面语言。源码里写中文，英文放在内嵌的 en.txt（每行“中文 = English”），查不到时显示中文。
    /// 语言在启动时确定，切换后重新打开窗口。
    /// </summary>
    static class L
    {
        public static readonly bool En;
        static readonly Dictionary<string, string> map = new Dictionary<string, string>();

        static L()
        {
            string v = Prefs.ForceLang ?? Prefs.Get("lang", "auto");
            En = v == "en" || v != "zh" && !CultureInfo.InstalledUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            if (!En) return;
            var c = new CultureInfo("en-US");
            CultureInfo.DefaultThreadCurrentCulture = c;      // 日期里的月份名、数字格式
            Thread.CurrentThread.CurrentCulture = c;
            try
            {
                using (var s = typeof(L).Assembly.GetManifestResourceStream("GeekCleaner.en.txt"))
                using (var r = new StreamReader(s, Encoding.UTF8))
                    for (string l; (l = r.ReadLine()) != null; )
                    {
                        int i = l.IndexOf(" = ", StringComparison.Ordinal);
                        if (i <= 0 || l[0] == '#') continue;
                        map[Raw(l.Substring(0, i))] = Raw(l.Substring(i + 3));
                    }
            }
            catch { }
        }

        // 行内的 \n 是换行，␣ 是首尾的空格
        static string Raw(string s) { return s.Replace("\\n", "\n").Replace("\\t", "\t").Replace('␣', ' '); }

        public static string T(string zh)
        {
            string v;
            return En && zh != null && map.TryGetValue(zh, out v) ? v : zh;
        }

        static readonly Regex One = new Regex(@"(?<![\d.,])1 ((?:\w+ ){0,2})(duplicates|batches|moves|groups|items|files|apps|games|drives|folders|copies|sets|programs|days|months|years|steps|entries|parts|formats|services)\b( are\b| were\b| have\b| need\b)?", RegexOptions.Compiled);

        /// <summary>英文的单数形式：“1 files” → “1 file”。</summary>
        public static string Fix(string s)
        {
            if (!En || string.IsNullOrEmpty(s) || s.IndexOf('1') < 0) return s;
            return One.Replace(s, delegate(Match m) { string w = m.Groups[2].Value; return "1 " + m.Groups[1].Value + (w == "copies" ? "copy" : w == "entries" ? "entry" : w == "batches" ? "batch" : w.Substring(0, w.Length - 1)) + Verb(m.Groups[3].Value); });
        }

        static string Verb(string v) { return v == " are" ? " is" : v == " were" ? " was" : v == " have" ? " has" : v == " need" ? " needs" : v; }

        /// <summary>带编号占位符的句子，两种语言的词序可以不同。</summary>
        public static string F(string zh, params object[] a) { return Fix(string.Format(T(zh), a)); }

        /// <summary>“C 盘” / “Drive C”。</summary>
        public static string Drive(string root) { string c = root.TrimEnd('\\', ':'); return En ? "drive " + c : c + " 盘"; }
        public static string DriveCap(string root) { string c = root.TrimEnd('\\', ':'); return En ? "Drive " + c : c + " 盘"; }
        public static string Comma { get { return En ? ", " : "、"; } }
    }
}
