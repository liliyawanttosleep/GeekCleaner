using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>计划移动的一个文件。</summary>
    class MoveItem
    {
        public string From, To, Group = "", Why = "";
        public long Size;
        public bool Checked = true;
    }

    class MoveLog
    {
        public string File, Label = "";
        public DateTime When;
        public int Back;     // 撤销时实际放回的个数
        public List<string[]> Pairs = new List<string[]>();     // { 原位置, 新位置 }
    }

    class MoveResult
    {
        public int Done;
        public bool Canceled;
        public List<string> Failed = new List<string>();
        public List<KeyValuePair<string, long>> Gone = new List<KeyValuePair<string, long>>();
    }

    /// <summary>移动文件并记录，可以撤销。不覆盖任何文件；跨磁盘时先复制、逐字节核对，再删除原文件。</summary>
    static class Mover
    {
        static string LogDir { get { return Path.Combine(Util.DataRoot, "moves"); } }

        /// <summary>目标已被占用时在后面加 (2)、(3)…</summary>
        public static string FreeName(string to, HashSet<string> taken)
        {
            string dir = Path.GetDirectoryName(to), n = Path.GetFileNameWithoutExtension(to), ext = Path.GetExtension(to), t = to;
            for (int i = 2; File.Exists(t) || Directory.Exists(t) || (taken != null && taken.Contains(t)); i++) t = Path.Combine(dir, n + " (" + i + ")" + ext);
            if (taken != null) taken.Add(t);
            return t;
        }

        public static MoveResult Run(List<MoveItem> items, string label, Action<string> progress, CancellationToken ct)
        {
            var r = new MoveResult();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items) it.To = FreeName(it.To, taken);
            Directory.CreateDirectory(LogDir);
            string log = FreeName(Path.Combine(LogDir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"), null);
            // 先把整个计划写下来：中途断电或崩溃也能撤销已经移动的部分
            Save(log, label, items);
            var done = new List<MoveItem>();
            int n = 0;
            foreach (var it in items)
            {
                if (ct.IsCancellationRequested) { r.Canceled = true; break; }
                if (progress != null) progress(L.F("正在移动 {0} / {1}：{2}", (++n), items.Count, Path.GetFileName(it.From)));
                string err = One(it.From, it.To);
                if (err == null) { done.Add(it); r.Gone.Add(new KeyValuePair<string, long>(it.From, it.Size)); }
                else r.Failed.Add(L.F("{0}：{1}", Path.GetFileName(it.From), err));
            }
            r.Done = done.Count;
            if (done.Count > 0) Save(log, label, done); else File.Delete(log);
            return r;
        }

        static void Save(string log, string label, List<MoveItem> items)
        {
            File.WriteAllText(log, label + "\r\n" + string.Concat(items.Select(i => i.From + "\t" + i.To + "\r\n")), Encoding.UTF8);
        }

        static string One(string from, string to)
        {
            string tmp = to + ".gctmp";
            try
            {
                if (!File.Exists(from)) return L.T("文件已经不在了");
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                if (File.Exists(to)) return L.T("目标位置已有同名文件");
                if (string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) { File.Move(from, to); return null; }
                if (File.Exists(tmp)) File.Delete(tmp);     // 上次中途关闭留下的半个副本，原文件还在
                File.Copy(from, tmp, false);
                if (!Same(from, tmp)) { File.Delete(tmp); return L.T("复制后核对不一致，原文件没有动"); }
                File.Move(tmp, to);
                try { File.Delete(from); }
                catch (Exception ex) { File.Delete(to); return L.F("原文件正在使用，没有搬：{0}", ex.Message.Trim()); }
                return null;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp) && File.Exists(from)) File.Delete(tmp); } catch { }
                return ex.Message.Trim();
            }
        }

        static FileStream Read(string p) { return new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan); }

        static int Fill(Stream s, byte[] b) { int n = 0, k; while (n < b.Length && (k = s.Read(b, n, b.Length - n)) > 0) n += k; return n; }

        /// <summary>逐字节比较两个文件。</summary>
        public static bool Same(string a, string b)
        {
            using (var x = Read(a))
            using (var y = Read(b))
            {
                if (x.Length != y.Length) return false;
                byte[] p = new byte[1 << 20], q = new byte[1 << 20];
                while (true)
                {
                    int n = Fill(x, p), m = Fill(y, q);
                    if (n != m) return false;
                    if (n == 0) return true;
                    for (int i = 0; i < n; i++) if (p[i] != q[i]) return false;
                }
            }
        }

        public static List<MoveLog> Logs()
        {
            var l = new List<MoveLog>();
            if (!Directory.Exists(LogDir)) return l;
            foreach (string f in Directory.GetFiles(LogDir, "*.txt").OrderByDescending(x => x))
                try
                {
                    string[] lines = File.ReadAllLines(f, Encoding.UTF8);
                    var m = new MoveLog { File = f, Label = lines[0], When = File.GetLastWriteTime(f) };
                    foreach (string s in lines.Skip(1)) { string[] p = s.Split('\t'); if (p.Length == 2) m.Pairs.Add(p); }
                    if (m.Pairs.Count > 0) l.Add(m);
                }
                catch { }
            return l;
        }

        /// <summary>上次搬移中途被关闭：删掉半个副本，记录里只留真正搬走的。</summary>
        public static void Tidy()
        {
            foreach (var m in Logs())
                try
                {
                    foreach (var p in m.Pairs) if (File.Exists(p[0]) && File.Exists(p[1] + ".gctmp")) File.Delete(p[1] + ".gctmp");
                    var real = m.Pairs.Where(p => File.Exists(p[1]) || !File.Exists(p[0])).ToList();
                    if (real.Count == 0) File.Delete(m.File);
                    else if (real.Count < m.Pairs.Count) Save(m.File, m.Label, real.Select(p => new MoveItem { From = p[0], To = p[1] }).ToList());
                }
                catch { }     // 正在被另一个窗口使用
        }

        /// <summary>这次移动的文件后来又被移动过：返回那些更晚的记录，从最晚的开始。要按这个顺序先撤销它们。</summary>
        public static List<MoveLog> After(MoveLog m)
        {
            var at = new HashSet<string>(m.Pairs.Select(p => p[1]), StringComparer.OrdinalIgnoreCase);
            var res = new List<MoveLog>();
            foreach (var l in Logs().Where(x => string.CompareOrdinal(x.File, m.File) > 0).OrderBy(x => x.File, StringComparer.Ordinal))
            {
                if (!l.Pairs.Any(p => at.Contains(p[0]))) continue;
                foreach (var p in l.Pairs) at.Add(p[1]);
                res.Insert(0, l);
            }
            return res;
        }

        /// <summary>撤销一次移动，返回没能放回的说明。全部放回后删除记录。</summary>
        public static List<string> Undo(MoveLog m, Action<string> progress)
        {
            var failed = new List<string>();
            var keep = new List<MoveItem>();
            foreach (var p in m.Pairs)
            {
                if (progress != null) progress(L.F("正在放回：{0}", Path.GetFileName(p[0])));
                if (!File.Exists(p[1])) { if (!File.Exists(p[0])) failed.Add(L.F("{0}：文件已被移走或删除", Path.GetFileName(p[1]))); continue; }
                string err = File.Exists(p[0]) ? L.T("原位置已有同名文件") : One(p[1], p[0]);
                if (err != null) { failed.Add(L.F("{0}：{1}", Path.GetFileName(p[1]), err)); keep.Add(new MoveItem { From = p[0], To = p[1] }); continue; }
                m.Back++;
                // 归类时新建的文件夹，搬空后一并去掉
                try { string d = Path.GetDirectoryName(p[1]); if (Directory.GetFileSystemEntries(d).Length == 0 && Util.IsSafePath(d)) Directory.Delete(d, false); } catch { }
            }
            if (keep.Count == 0) File.Delete(m.File); else Save(m.File, m.Label, keep);
            return failed;
        }
    }

    /// <summary>给散放的文件判断该放到哪里。文字内容只在本机读取开头，不联网。</summary>
    static class Sorter
    {
        public static readonly string[] Modes = { L.T("按类型"), L.T("按用途"), L.T("按时间"), L.T("放回系统文件夹") };
        public static readonly string[] ModeTips = { L.T("图片、文档、压缩包各放一个文件夹。"), L.T("看文件名和文档开头，按发票、合同、作业这类用途分。"), L.T("按修改的年份分。"), L.T("放回系统的图片、视频、音乐、文档文件夹。") };

        static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".lnk", ".url", ".ini", ".crdownload", ".part", ".partial", ".tmp", ".gctmp" };
        static readonly HashSet<string> TextExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".csv", ".tex", ".rtf", ".html", ".htm", ".log" };

        class Topic { public string Folder; public Regex Re; }
        static Topic T(string f, string re) { return new Topic { Folder = f, Re = new Regex(re, RegexOptions.IgnoreCase) }; }
        static readonly Topic[] Topics = {
            T(L.T("发票和账单"), @"发票|账单|账本|账目|记账|开支|工资|理财|收据|流水|对账|报销|订单|invoice|receipt|statement|billing"),
            T(L.T("合同和协议"), @"合同|协议|租赁|授权书|甲方|乙方|contract|agreement|\bnda\b|lease"),
            T(L.T("简历和求职"), @"简历|求职|面试|resume|résumé|curriculum vitae|(?<![a-z])cv(?![a-z])|cover.?letter"),
            T(L.T("证件和证明"), @"身份证|护照|签证|驾照|证明|成绩单|证书|passport|(?<![a-z])visa(?![a-z])|transcript|certificate|i-?20(?!\d)"),
            T(L.T("课程和作业"), @"作业|课件|习题|试卷|考试|实验报告|讲义|课程|homework|(?<![a-z])hw\s?_?\d|assignment|lecture|(?<![a-z])(exam|quiz|midterm|final)(?![a-z])|syllabus"),
            T(L.T("论文和文献"), @"论文|文献|摘要|参考文献|thesis|dissertation|arxiv|(?<![a-z])(paper|abstract|references)(?![a-z])"),
            T(L.T("说明和教程"), @"说明书|使用说明|说明文档|教程|手册|指南|manual|(?<![a-z])guide|readme|tutorial"),
            T(L.T("旅行和生活"), @"旅行|旅游|行程|攻略|购物|菜谱|食谱|机票|酒店|装修|体检|病历|itinerary|(?<![a-z])(trip|travel|recipe|shopping)(?![a-z])"),
            T(L.T("账号资料"), @"账号|密码|口令|password|(?<![a-z])(account|login)s?(?![a-z])"),
            T(L.T("工作文档"), @"会议|纪要|[日周月]报|方案|计划|报告|总结|策划|预算|meeting|report|proposal|(?<![a-z])plan(?![a-z])|budget"),
            T(L.T("笔记"), @"笔记|日记|备忘|待办|清单|摘抄|书单|灵感|代码片段|snippet|(?<![a-z])notes?(?![a-z])|todo|memo")
        };

        public static IEnumerable<string> TopicNames { get { return Topics.Select(t => t.Folder).Concat(new[] { L.T("图片"), L.T("视频"), L.T("压缩包"), L.T("其他") }); } }

        /// <summary>这个文件夹不适合整理时返回原因。</summary>
        public static string Blocked(string dir)
        {
            if (!Directory.Exists(dir)) return L.T("文件夹不存在。");
            foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
            {
                string p = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(p) && Util.IsUnder(dir, p)) return L.T("这里是系统或程序的文件夹。");
            }
            if (string.Equals(dir.TrimEnd('\\'), Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return L.T("这里是系统盘的根目录。");
            if (Guard.SteamLibraries().Any(l => Util.IsUnder(dir, l))) return L.T("这里是 Steam 游戏库。");
            var app = Guard.KnownApps.FirstOrDefault(a => a.InstallLocation != null && !a.LocationGuessed && a.InstallLocation.Length > 3 && Util.IsUnder(dir, a.InstallLocation));
            if (app != null) return L.F("这里是「{0}」的程序文件夹。", app.Name);
            for (string d = dir; d != null; d = Path.GetDirectoryName(d)) if (Directory.Exists(Path.Combine(d, ".git"))) return L.T("这里是代码项目。");
            foreach (string f in Directory.GetFiles(dir))
            {
                string n = Path.GetFileName(f).ToLowerInvariant();
                if (n.EndsWith(".sln") || n.EndsWith(".csproj") || n == "package.json" || n == "makefile" || n == "pyproject.toml" || n == "cargo.toml") return L.T("这里是代码项目。");
                if (n.EndsWith(".dll")) return L.T("这里有程序的运行文件，移动后程序可能打不开。");
            }
            return null;
        }

        /// <summary>列出移动计划。只看文件夹里直接散放的文件，不动子文件夹。</summary>
        public static List<MoveItem> Plan(string dir, int mode, CancellationToken ct)
        {
            var l = new List<MoveItem>();
            var ents = new List<FastDir.Ent>();
            if (!FastDir.List(dir, ents)) return l;
            foreach (var e in ents)
            {
                ct.ThrowIfCancellationRequested();
                string ext = Path.GetExtension(e.Name).ToLowerInvariant();
                if (e.IsDir || e.IsLink || (e.Attr & (FileAttributes.Hidden | FileAttributes.System)) != 0 || Skip.Contains(ext) || e.Name.StartsWith("~$")) continue;
                string path = Path.Combine(dir, e.Name), why, root = dir;
                int cat = FileCats.Of(ext.Length > 1 ? ext.Substring(1) : "");
                // 单个的程序不动：桌面图标、任务栏可能正指着它。安装包可以归类
                if (ext == ".dll" || ext == ".sys" || (ext == ".exe" || ext == ".msi" || ext == ".bat" || ext == ".cmd") && !Installer.IsMatch(e.Name)) continue;
                string folder;
                if (mode == 2) { folder = L.F("{0}年", e.Modified.Year); why = L.F("修改于 {0}", e.Modified.ToString("yyyy-MM-dd")); }
                else if (mode == 3)
                {
                    root = Home(cat);
                    if (root == null || string.Equals(root.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                    folder = "";
                    why = FileCats.Names[cat];
                }
                else if (mode == 1) folder = Content(path, e.Name, ext, cat, out why);
                else { folder = TypeFolder(e.Name, ext, cat); why = ext.Length > 1 ? L.F("{0} 文件", ext.Substring(1).ToUpperInvariant()) : L.T("没有扩展名"); }
                if (folder == null) continue;
                l.Add(new MoveItem { From = path, To = Path.Combine(root, folder, e.Name), Size = e.Size, Group = folder.Length > 0 ? folder : root, Why = why });
            }
            return l.OrderBy(i => i.Group, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.From, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static readonly Regex Installer = new Regex(@"setup|install|安装|driver|驱动|\.msi$", RegexOptions.IgnoreCase);

        static string Home(int cat)
        {
            return cat == 0 ? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) : cat == 1 ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) :
                   cat == 2 ? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) : cat == 3 ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : null;
        }

        static readonly Regex Shot = new Regex(@"截图|截屏|屏幕|screenshot|snipaste|capture", RegexOptions.IgnoreCase);

        static string TypeFolder(string name, string ext, int cat)
        {
            if (Installer.IsMatch(name) && (ext == ".exe" || ext == ".msi")) return L.T("安装包");
            if (cat == 1 && Shot.IsMatch(name)) return L.T("截图");
            if (cat == 3) return ext == ".pdf" ? "PDF" : ext.StartsWith(".xls") || ext == ".csv" ? L.T("表格") : ext.StartsWith(".ppt") || ext == ".odp" ? L.T("演示文稿") : ext.StartsWith(".doc") || ext == ".odt" || ext == ".rtf" ? L.T("Word 文档") : L.T("文本");
            if (ext.StartsWith(".htm")) return L.T("网页");
            if (cat == 9) return L.T("虚拟磁盘");
            return cat <= 5 || cat == 8 ? FileCats.Names[cat] : L.T("其他");
        }

        static string Content(string path, string name, string ext, int cat, out string why)
        {
            why = "";
            if (cat != 3) { why = FileCats.Names[cat]; return TypeFolder(name, ext, cat); }
            string bare = Regex.Replace(name, @"(\.(old|bak|orig|backup))?(\.\w{1,5})?(\.(old|bak|orig|backup))?$", "", RegexOptions.IgnoreCase).Replace('_', ' '), text = null;
            foreach (var t in Topics)
            {
                var m = t.Re.Match(bare);
                if (m.Success) { why = L.F("文件名含「{0}」", m.Value.Trim()); return t.Folder; }
            }
            try { text = Head(path, ext); } catch { }
            if (!string.IsNullOrEmpty(text))
            {
                Topic best = null;
                int top = 1;       // 只出现一次不算数
                foreach (var t in Topics) { int n = t.Re.Matches(text).Count; if (n > top) { top = n; best = t; } }
                if (best != null) { why = L.F("内容里提到「{0}」等 {1} 处", best.Re.Match(text).Value.Trim(), top); return best.Folder; }
            }
            why = text == null ? L.T("只能看文件名，没有判断出用途") : L.T("没有判断出用途");
            return L.T("其他文档");
        }

        /// <summary>
        /// PDF 里能直接读到的文字：标题，加上前几页的正文。只处理常见的压缩方式和单字节编码（英文、数字居多），
        /// 中文字体多半有自己的编码表，读不出来时返回空字符串，仍按文件名判断。
        /// </summary>
        static string PdfText(string path)
        {
            byte[] b;
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                b = new byte[(int)Math.Min(s.Length, 3 << 20)];
                int at = 0, n;
                while (at < b.Length && (n = s.Read(b, at, b.Length - at)) > 0) at += n;
            }
            string raw = Encoding.GetEncoding(28591).GetString(b);
            var sb = new StringBuilder();
            foreach (Match m in Regex.Matches(raw, @"/(Title|Subject|Keywords)\s*(\((?:[^()\\]|\\.){1,300}\)|<[0-9A-Fa-f\s]{4,1200}>)")) sb.Append(PdfString(m.Groups[2].Value)).Append('\n');
            int streams = 0;
            for (int i = raw.IndexOf("stream", StringComparison.Ordinal); i >= 0 && streams < 40 && sb.Length < 6000; i = raw.IndexOf("stream", i + 6, StringComparison.Ordinal))
            {
                if (i >= 3 && raw.Substring(i - 3, 3) == "end") continue;
                string dict = raw.Substring(Math.Max(0, i - 400), Math.Min(400, i));
                int open = dict.LastIndexOf(" obj", StringComparison.Ordinal);
                if (open >= 0) dict = dict.Substring(open);
                if (dict.IndexOf("/Image", StringComparison.Ordinal) >= 0 || dict.IndexOf("/Length1", StringComparison.Ordinal) >= 0 || dict.IndexOf("/FontFile", StringComparison.Ordinal) >= 0) continue;
                int start = i + 6;
                while (start < b.Length && (b[start] == 13 || b[start] == 10)) start++;
                streams++;
                string t = null;
                try
                {
                    if (dict.IndexOf("/FlateDecode", StringComparison.Ordinal) >= 0)
                        using (var ms = new MemoryStream(b, start + 2, Math.Max(0, b.Length - start - 2)))
                        using (var z = new DeflateStream(ms, CompressionMode.Decompress))
                        {
                            var o = new byte[200000];
                            int n = 0, k;
                            try { while (n < o.Length && (k = z.Read(o, n, o.Length - n)) > 0) n += k; } catch (InvalidDataException) { }
                            t = Encoding.GetEncoding(28591).GetString(o, 0, n);
                        }
                    else if (dict.IndexOf("/Filter", StringComparison.Ordinal) < 0) { int end = raw.IndexOf("endstream", start, StringComparison.Ordinal); if (end > start) t = raw.Substring(start, Math.Min(200000, end - start)); }
                }
                catch { }
                if (t == null || t.IndexOf("BT", StringComparison.Ordinal) < 0) continue;
                foreach (Match m in Regex.Matches(t, @"\[((?:[^\[\]()\\]|\\.|\((?:[^()\\]|\\.)*\))*)\]\s*TJ|(\((?:[^()\\]|\\.)*\))\s*(?:Tj|'|"")"))
                {
                    if (m.Groups[2].Success) { sb.Append(PdfString(m.Groups[2].Value)).Append(' '); continue; }
                    foreach (Match p in Regex.Matches(m.Groups[1].Value, @"(\((?:[^()\\]|\\.)*\))|(-?[\d.]+)"))
                    {
                        double gap;
                        if (p.Groups[1].Success) sb.Append(PdfString(p.Groups[1].Value));
                        else if (double.TryParse(p.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out gap) && gap < -200) sb.Append(' ');     // 字距很大就是单词间的空格
                    }
                    sb.Append(' ');
                }
            }
            return sb.Length > 4000 ? sb.ToString(0, 4000) : sb.ToString();
        }

        static string PdfString(string s)
        {
            byte[] v;
            if (s[0] == '<')
            {
                string h = Regex.Replace(s, @"[^0-9A-Fa-f]", "");
                v = Enumerable.Range(0, h.Length / 2).Select(i => Convert.ToByte(h.Substring(i * 2, 2), 16)).ToArray();
            }
            else
                v = Encoding.GetEncoding(28591).GetBytes(Regex.Replace(s.Substring(1, s.Length - 2), @"\\([0-7]{1,3}|.)", delegate(Match m)
                {
                    string c = m.Groups[1].Value;
                    if (char.IsDigit(c[0])) return ((char)(Convert.ToInt32(c, 8) & 255)).ToString();
                    return c == "n" || c == "r" || c == "t" ? " " : c;
                }));
            return v.Length > 2 && v[0] == 0xFE && v[1] == 0xFF ? Encoding.BigEndianUnicode.GetString(v, 2, v.Length - 2) : new string(Encoding.GetEncoding(1252).GetString(v).Where(c => c >= ' ').ToArray());
        }

        /// <summary>读取文档开头约 4000 字。旧版 .doc、.xls 等格式读不了，返回 null。</summary>
        static string Head(string path, string ext)
        {
            if (TextExt.Contains(ext))
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[8192];
                    int n = s.Read(b, 0, b.Length);
                    if (n >= 2 && (b[0] == 0xFF && b[1] == 0xFE)) return Encoding.Unicode.GetString(b, 2, n - 2);
                    string u = Encoding.UTF8.GetString(b, 0, n);
                    return u.Count(c => c == '\uFFFD') > 3 ? Encoding.GetEncoding(936).GetString(b, 0, n) : u;
                }
            if (ext == ".pdf") return PdfText(path);
            string part = ext == ".docx" ? "word/document.xml" : ext == ".pptx" ? "ppt/slides/slide1.xml" : ext == ".xlsx" ? "xl/sharedStrings.xml" : null;
            if (part == null) return null;
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var z = new ZipArchive(s, ZipArchiveMode.Read))
            {
                var en = z.GetEntry(part);
                if (en == null) return "";
                using (var r = new StreamReader(en.Open(), Encoding.UTF8))
                {
                    var c = new char[60000];
                    int n = r.ReadBlock(c, 0, c.Length);
                    string t = Regex.Replace(new string(c, 0, n), "<[^>]*>", "");
                    return t.Length > 4000 ? t.Substring(0, 4000) : t;
                }
            }
        }
    }

    class DupFile { public FileStat F; public bool Checked; public DupGroup G; }
    class DupGroup
    {
        public List<DupFile> Files = new List<DupFile>();
        public long Save { get { return Files.Where(f => f.Checked).Sum(f => f.F.Size); } }
    }

    /// <summary>找内容相同的文件：大小相同 → 比较头、中、尾三段。真正处理前再逐字节核对。</summary>
    static class DupFinder
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, [Out] byte[] info);

        static string Key(FileStat f)
        {
            try
            {
                using (var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096))
                using (var md = new System.Security.Cryptography.SHA1CryptoServiceProvider())
                {
                    var inf = new byte[52];
                    // 硬链接：几个名字指向同一份数据，删掉也不会腾出空间
                    if (GetFileInformationByHandle(s.SafeFileHandle, inf) && BitConverter.ToUInt32(inf, 40) > 1) return null;
                    const int part = 65536;
                    var b = new byte[part * 3];
                    int n = 0;
                    foreach (long pos in new[] { 0L, Math.Max(0, s.Length / 2 - part / 2), Math.Max(0, s.Length - part) }) { s.Position = pos; n += s.Read(b, n, part); }
                    return s.Length + Path.GetExtension(f.Path).ToLowerInvariant() + ":" + BitConverter.ToString(md.ComputeHash(b, 0, n));
                }
            }
            catch { return null; }
        }

        static readonly Regex CopyName = new Regex(@"\(\d+\)|（\d+）| - 副本|副本|copy", RegexOptions.IgnoreCase);
        static readonly Regex TempPlace = new Regex(@"\\(Downloads|Desktop|Temp|WeChat Files|xwechat_files|Tencent Files)\\", RegexOptions.IgnoreCase);

        /// <summary>去掉“副本”“(1)”这类标记后的名字。</summary>
        static string Plain(string path) { return Regex.Replace(CopyName.Replace(Path.GetFileNameWithoutExtension(path), ""), @"[\s\-_]+", "").ToLowerInvariant(); }

        public static List<DupGroup> Find(List<FileStat> files, Action<string> progress, CancellationToken ct)
        {
            var same = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
            var keys = new System.Collections.Concurrent.ConcurrentDictionary<FileStat, string>();
            int n = 0;
            Parallel.ForEach(same, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, delegate(FileStat f)
            {
                string k = Key(f);
                if (k != null) keys[f] = k;
                int c = Interlocked.Increment(ref n);
                if (c % 50 == 0 && progress != null) progress(L.F("正在比较 {0} / {1}", c, same.Count));
            });
            var res = new List<DupGroup>();
            foreach (var g in keys.GroupBy(k => k.Value).Where(g => g.Count() > 1))
            {
                // 保留：不在下载、桌面这类临时位置的，名字不带“副本”“(1)”的，最早的
                var l = g.Select(k => k.Key).OrderBy(f => TempPlace.IsMatch(f.Path)).ThenBy(f => CopyName.IsMatch(Path.GetFileName(f.Path))).ThenBy(f => f.Modified).ThenBy(f => f.Path.Length).ToList();
                var d = new DupGroup();
                for (int i = 0; i < l.Count; i++) d.Files.Add(new DupFile { F = l[i], Checked = i > 0 && (l[i].Size >= DiskScan.MinFile || Plain(l[i].Path) == Plain(l[0].Path)), G = d });     // 名字不同的小文档不默认勾选
                res.Add(d);
            }
            return res.OrderByDescending(d => d.Save).ToList();
        }
    }

    // =====================================================================
    //  整理文件页
    // =====================================================================
    partial class MainForm
    {
        readonly Panel pageOrg = new Panel(), orgBar = new Panel();
        PageHead orgHead;
        Btn orgDo, orgNext, orgOne, orgUndo, orgTo, orgTargetBtn, orgFind;
        Label orgWhere, orgHow;
        string orgName = L.T("桌面");
        class OrgGroup { public string Text; public List<MoveItem> Items; }
        readonly DarkList orgList = new DarkList();
        readonly List<Chip> orgModes = new List<Chip>(), orgPlaces = new List<Chip>(), orgWays = new List<Chip>(), orgKinds = new List<Chip>();
        readonly List<object> orgRows = new List<object>();        // OrgGroup 分组标题 / MoveItem / DupFile
        List<MoveItem> plan = new List<MoveItem>();
        List<DupGroup> dups;
        List<FileStat> moveCustom;
        int orgMode, orgWay, orgKind, orgGen;
        string orgDir, orgBlocked, moveTo, moveRoot, orgNote, orgShown;
        bool orgBusy, orgBack;
        readonly HashSet<string> orgOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // 用户取消勾选的，换分法后仍然不勾
        readonly Dictionary<string, string> orgPick = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);     // “分法|文件” → 用户改选的文件夹

        void BuildOrg()
        {
            orgDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            orgHead = new PageHead(L.T("整理文件"), "");
            orgDo = Action(L.T("移动"), null, 1, delegate { OrgRun(); }, null);
            orgUndo = Action(L.T("撤销") + "  ▾", null, 0, delegate { ShowUndo(); }, L.T("把以前整理或搬走的文件放回原处"));
            orgTo = Action(L.T("改放到…"), null, 0, delegate { RegroupMenu(false); }, null);
            orgNext = NextStep();
            orgOne = Action(L.T("每组只留一份"), null, 1, delegate { foreach (var d in dups) for (int i = 0; i < d.Files.Count; i++) d.Files[i].Checked = i > 0; orgList.Invalidate(); UpdateOrgHead(); }, L.T("替你勾选多余的：留下的优先是不在下载、桌面里的，名字不带“副本”的，最早的"));
            orgHead.Buttons(orgDo, orgNext, orgOne, orgTo, orgUndo);
            orgHead.Toggle(orgOne, false);
            orgHead.Toggle(orgNext, false);
            orgHead.Toggle(orgTo, false);

            orgBar.Dock = DockStyle.Top;
            orgBar.Height = S(80);
            orgBar.BackColor = Theme.Bg;
            int x = S(28);
            string[] modes = { L.T("归类"), L.T("重复文件"), L.T("搬到其他磁盘") };
            for (int i = 0; i < modes.Length; i++)
            {
                var c = new Chip(modes[i]) { Radio = true, Checked = i == 0, Tag = i, Location = new Point(x, S(2)) };
                c.Changed += delegate(object o, EventArgs e) { moveCustom = null; SetOrgMode((int)((Chip)o).Tag); };
                x += c.Width + S(6);
                orgModes.Add(c);
                orgBar.Controls.Add(c);
            }
            orgWhere = Caption(L.T("整理哪里"), 42);
            orgHow = Caption(L.T("怎么分"), 80);
            string[] places = { L.T("桌面"), L.T("下载"), L.T("文档"), L.T("其他文件夹…") };
            for (int i = 0; i < places.Length; i++)
            {
                var c = new Chip(places[i]) { Radio = i < 3, Checked = i == 0, Tag = i };
                c.Changed += delegate(object o, EventArgs e) { int k = (int)((Chip)o).Tag; if (k < 3) { PickCommon(k); PlanSort(); } else BrowseFolder(); };
                orgPlaces.Add(c);
                orgBar.Controls.Add(c);
            }
            for (int i = 0; i < Sorter.Modes.Length; i++)
            {
                var c = new Chip(Sorter.Modes[i]) { Radio = true, Checked = i == 0, Tag = i };
                tips.SetToolTip(c, Sorter.ModeTips[i]);
                c.Changed += delegate(object o, EventArgs e) { orgWay = (int)((Chip)o).Tag; foreach (Chip k in orgWays) k.Checked = k == o; PlanSort(); };
                orgWays.Add(c);
                orgBar.Controls.Add(c);
            }
            orgFind = Action(L.T("开始查找"), null, 0, delegate { FindDups(); }, null);
            orgFind.Small = true;
            orgFind.SetBounds(S(28), S(42), orgFind.Width, S(28));
            orgBar.Controls.Add(orgFind);
            orgTargetBtn = new Btn(L.F("搬到 {0}", L.Drive("D")) + "  ▾", null, 0) { Small = true, Height = S(28), Location = new Point(S(28), S(42)) };
            orgTargetBtn.Click += delegate { TargetMenu(); };
            orgBar.Controls.Add(orgTargetBtn);
            string[] kinds = { L.T("旧视频"), L.T("旧安装包和压缩包"), L.T("其他大文件") };
            for (int i = 0; i < kinds.Length; i++)
            {
                var c = new Chip(kinds[i]) { Radio = true, Checked = i == 0, Tag = i };
                c.Changed += delegate(object o, EventArgs e) { orgKind = (int)((Chip)o).Tag; foreach (Chip k in orgKinds) k.Checked = k == o; moveCustom = null; PlanMove(); };
                orgKinds.Add(c);
                orgBar.Controls.Add(c);
            }
            FlowOrg();

            orgList.Dock = DockStyle.Fill;
            orgList.VirtualMode = true;
            orgList.MultiSelect = true;
            orgList.RowHeight(S(46));
            orgList.Columns.Add(L.T("文件"), S(400));
            orgList.Columns.Add(L.T("移到"), S(210));
            orgList.Columns.Add(L.T("大小"), S(96), HorizontalAlignment.Right);
            orgList.FillColumn = 0;
            orgList.RetrieveVirtualItem += delegate(object o, RetrieveVirtualItemEventArgs e)
            {
                object t = e.ItemIndex < orgRows.Count ? orgRows[e.ItemIndex] : null;
                var m = t as MoveItem;
                var d = t as DupFile;
                e.Item = new ListViewItem(m != null ? new[] { NameOf(m.From), orgMode == 2 ? FolderOf(m.To) : orgWay == 3 ? m.Group : m.Group, Util.FormatSize(m.Size) }
                    : d != null ? new[] { NameOf(d.F.Path), d.Checked ? L.T("移到恢复区") : L.T("保留"), Util.FormatSize(d.F.Size) } : new[] { "", "", "" }) { Tag = t };
            };
            orgList.HeaderGetter = li => { var h = li.Tag as OrgGroup; return h == null ? null : h.Text; };
            orgList.HeaderCheck = li => { var h = li.Tag as OrgGroup; if (h == null || h.Items == null) return -1; int n = h.Items.Count(i => i.Checked); return n == 0 ? 0 : n == h.Items.Count ? 1 : 2; };
            orgList.HeaderToggle = li => { var h = li.Tag as OrgGroup; if (h == null || h.Items == null || isBusy) return; bool all = h.Items.All(i => i.Checked); foreach (var i in h.Items) Tick(i, !all); UpdateOrgHead(); };
            orgList.SelectedIndexChanged += delegate { OrgButtons(); };
            orgList.VirtualItemsSelectionRangeChanged += delegate { OrgButtons(); };
            orgList.SubGetter = li =>
            {
                var m = li.Tag as MoveItem;
                var d = li.Tag as DupFile;
                return m != null ? (orgMode == 2 ? FolderOf(m.From) + "  ·  " : "") + m.Why : d != null ? FolderOf(d.F.Path) + "  ·  " + d.F.Modified.ToString("yyyy-MM-dd") : null;
            };
            orgList.PillColor = (li, col) => { var d = li.Tag as DupFile; return d != null && col == 1 ? (d.Checked ? Theme.Warn : Theme.Accent) : Color.Empty; };
            orgList.CheckGetter = li => { var m = li.Tag as MoveItem; var d = li.Tag as DupFile; return m != null ? m.Checked : d != null && d.Checked; };
            orgList.CheckToggle = li =>
            {
                if (isBusy) return;
                var m = li.Tag as MoveItem;
                var d = li.Tag as DupFile;
                if (m != null) Tick(m, !m.Checked);
                if (d != null)
                {
                    if (!d.Checked && d.G.Files.Count(f => !f.Checked) <= 1) { status.Text = L.T("每组至少保留一份。"); return; }
                    d.Checked = !d.Checked;
                }
                orgList.Invalidate();
                UpdateOrgHead();
            };
            orgList.DoubleClick += delegate { RevealOrg(); };
            orgList.ContextMenuStrip = PopMenu(() => orgList.SelectedIndices.Count > 0, L.T("改放到…"), (Action)delegate { RegroupMenu(true); }, L.T("打开所在位置"), (Action)RevealOrg);
            orgList.ContextMenuStrip.Opening += delegate { orgList.ContextMenuStrip.Items[0].Visible = orgMode == 0 && orgWay != 3 && OrgSel().Count > 0; };
            // 点「移到」一栏可以直接改
            orgList.MouseUp += delegate(object o, MouseEventArgs e) { var h = orgList.HitTest(e.Location); if (e.Button == MouseButtons.Left && ModifierKeys == Keys.None && orgMode == 0 && orgWay != 3 && !isBusy && h.Item != null && h.Item.SubItems.IndexOf(h.SubItem) == 1 && OrgSel().Count > 0) RegroupMenu(true); };

            var wrap = Wrap();
            wrap.Controls.Add(orgList);
            pageOrg.Controls.Add(wrap);
            pageOrg.Controls.Add(orgBar);
            pageOrg.Controls.Add(orgHead);
            pageOrg.VisibleChanged += delegate { if (pageOrg.Visible && !isBusy) SetOrgMode(orgMode); };
        }

        void RevealOrg()
        {
            if (orgList.SelectedIndices.Count == 0) return;
            object t = orgRows[orgList.SelectedIndices[0]];
            var m = t as MoveItem;
            var d = t as DupFile;
            if (m != null) Reveal(m.From); else if (d != null) Reveal(d.F.Path);
        }

        void OpenOrganizer(int mode)
        {
            orgMode = mode;
            moveCustom = null;
            Go(POrg);
        }

        void SetOrgMode(int m)
        {
            orgMode = m;
            foreach (Chip c in orgModes) c.Checked = (int)c.Tag == m;
            orgBar.Height = S(m == 0 ? 118 : 80);
            orgWhere.Visible = orgHow.Visible = m == 0;
            foreach (Chip c in orgPlaces.Concat(orgWays)) c.Visible = m == 0;
            orgFind.Visible = m == 1;
            orgTargetBtn.Visible = m == 2;
            orgUndo.Say(m == 1 ? L.T("去恢复区找回") : L.T("撤销") + "  ▾");
            foreach (Chip c in orgKinds) c.Visible = m == 2 && moveCustom == null;
            orgList.Columns[1].Text = m == 1 ? L.T("处理") : L.T("移到");
            FlowOrg();
            if (m == 0) PlanSort(); else if (m == 2) PlanMove(); else { FillOrg(); if (dups == null && scan != null && !isBusy) FindDups(); }
        }

        Label Caption(string t, int y)
        {
            var l = new Label { Text = t, ForeColor = Theme.Sub, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Bounds = new Rectangle(S(28), S(y), S(L.En ? 92 : 68), S(28)) };
            orgBar.Controls.Add(l);
            return l;
        }

        static void Flow(int x, int y, List<Chip> chips) { foreach (Chip c in chips) { c.Location = new Point(x, S(y)); x += c.Width + S(6); } }

        void FlowOrg()
        {
            Flow(orgWhere.Right + S(4), 42, orgPlaces);
            Flow(orgWhere.Right + S(4), 80, orgWays);
            Flow(orgTargetBtn.Right + S(12), 42, orgKinds);
        }

        /// <summary>文件夹按钮上显示里面有多少散放的文件。</summary>
        void FolderChips()
        {
            string[] n = { L.T("桌面"), L.T("下载"), L.T("文档") };
            for (int i = 0; i < 3; i++) orgPlaces[i].Say(n[i] + (loose[i] > 0 ? " " + loose[i] : ""));
            FlowOrg();
        }

        void PickCommon(int i)
        {
            orgDir = CommonDirs(pc)[i];
            orgName = new[] { L.T("桌面"), L.T("下载"), L.T("文档") }[i];
            foreach (Chip c in orgPlaces) c.Checked = (int)c.Tag == i;
            orgPlaces[3].Say(L.T("其他文件夹…"));
            FlowOrg();
        }

        void BrowseFolder()
        {
            string was = orgDir;
            using (var d = new FolderBrowserDialog { Description = L.T("选择要整理的文件夹"), ShowNewFolderButton = false })
                if (d.ShowDialog(this) == DialogResult.OK) { orgDir = d.SelectedPath; orgName = NameOf(d.SelectedPath); }
            bool other = orgDir != was || !orgPlaces.Take(3).Any(c => c.Checked);
            foreach (Chip c in orgPlaces) if ((int)c.Tag == 3) c.Checked = other; else if (other) c.Checked = false;
            if (orgDir == was) return;
            orgPlaces[3].Say(orgName + " …");
            FlowOrg();
            PlanSort();
        }

        /// <summary>分得不对时，把选中的文件改放到别的文件夹。</summary>
        void RegroupMenu(bool atMouse)
        {
            var sel = OrgSel();
            if (sel.Count == 0) return;
            var m = NewMenu();
            var have = plan.Select(p => p.Group).Distinct().ToList();
            Action<string> add = delegate(string g)
            {
                m.Items.Add(new ToolStripMenuItem(g, null, delegate { Regroup(sel, g); }) { ForeColor = Theme.Text });
            };
            foreach (string g in have) add(g);
            m.Items.Add(new ToolStripSeparator());
            foreach (string g in Sorter.TopicNames.Where(t => !have.Contains(t))) add(g);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem(L.T("新文件夹…"), null, delegate { string g = Dlg.Input(this, L.T("放到新文件夹"), L.T("起个名字，会建在当前文件夹里。"), L.T("确定")); if (g != null) Regroup(sel, g); }) { ForeColor = Theme.Text });
            if (atMouse) m.Show(Cursor.Position); else m.Show(orgTo, new Point(orgTo.Width, orgTo.Height + S(4)), ToolStripDropDownDirection.BelowLeft);
        }

        void Regroup(List<MoveItem> sel, string g)
        {
            foreach (var i in sel) { i.Group = g; i.To = Path.Combine(orgDir, g, NameOf(i.From)); i.Why = L.T("你选的文件夹"); orgPick[orgWay + "|" + i.From] = g; Tick(i, true); }
            plan = SortPlan(plan);
            FillOrg();
            int at = orgRows.IndexOf(sel[0]);     // 停在刚才改的文件上，不跳回顶部
            if (at >= 0) try { orgList.EnsureVisible(orgRows.Count - 1); orgList.EnsureVisible(Math.Max(0, at - 1)); orgList.SelectedIndices.Add(at); } catch { }
        }

        List<MoveItem> OrgSel()
        {
            var l = new List<MoveItem>();
            foreach (int i in orgList.SelectedIndices) { var it = i < orgRows.Count ? orgRows[i] as MoveItem : null; if (it != null) l.Add(it); }
            return l;
        }

        void OrgButtons()
        {
            bool on = orgMode == 0 && orgWay != 3 && !isBusy && OrgSel().Count > 0;
            if (orgTo.Visible != on) orgHead.Toggle(orgTo, on);
        }

        void TargetMenu()
        {
            var m = NewMenu();
            string sys = SysRoot();
            foreach (string d in Util.FixedDrives().Where(x => !string.Equals(x, sys, StringComparison.OrdinalIgnoreCase)))
            {
                string r = d, free = "";
                try { free = "  " + L.F("剩 {0}", OverviewView.Short(new DriveInfo(d).AvailableFreeSpace)); } catch { }
                m.Items.Add(new ToolStripMenuItem(L.DriveCap(d) + free, null, delegate { moveTo = r; PlanMove(); }) { ForeColor = Theme.Text });
            }
            m.Show(orgTargetBtn, new Point(0, orgTargetBtn.Height + S(4)));
        }

        static string SysRoot() { return Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); }

        /// <summary>默认搬去的磁盘：系统盘以外剩余空间最多的；只有一个磁盘时为 null。</summary>
        string MoveTarget()
        {
            if (moveTo != null) return moveTo;
            string sys = SysRoot(), best = null;
            long top = 0;
            foreach (string d in Util.FixedDrives())
                try { long f = new DriveInfo(d).AvailableFreeSpace; if (!string.Equals(d, sys, StringComparison.OrdinalIgnoreCase) && f > top) { top = f; best = d; } } catch { }
            return best;
        }

        List<FileStat> MoveCandidates() { return MoveCandidates(0); }

        List<FileStat> MoveCandidates(int kind)
        {
            if (scan == null) return new List<FileStat>();
            string sys = SysRoot();
            var st = scan.Drives.FirstOrDefault(d => string.Equals(d.Root, sys, StringComparison.OrdinalIgnoreCase));
            if (st == null) return new List<FileStat>();
            DateTime old = DateTime.Now.AddDays(-180);
            return st.Files.Where(f => f.Size >= (kind == 2 ? 500L << 20 : 100L << 20) && f.Modified < old && Personal(f) &&
                                       (kind == 0 ? f.Cat == 0 : kind == 1 ? f.Cat == 4 || f.Cat == 5 : f.Cat != 0 && f.Cat != 4 && f.Cat != 5)).ToList();
        }

        async void PlanSort()
        {
            int g = ++orgGen;
            plan = new List<MoveItem>();
            string dir = orgDir;
            int way = orgWay;
            orgBusy = true;
            orgBlocked = null;
            FillOrg();
            string why = null;
            List<MoveItem> l = new List<MoveItem>();
            await Task.Run(delegate
            {
                try { why = Sorter.Blocked(dir); if (why == null) l = Sorter.Plan(dir, way, CancellationToken.None); }
                catch (Exception ex) { why = ex.Message; }
            });
            if (g != orgGen) return;
            orgBusy = false;
            orgBlocked = why;
            foreach (var i in l)
            {
                string to;
                if (orgOff.Contains(i.From)) i.Checked = false;
                if (way != 3 && orgPick.TryGetValue(way + "|" + i.From, out to)) { i.Group = to; i.To = Path.Combine(dir, to, NameOf(i.From)); i.Why = L.T("你选的文件夹"); }
            }
            plan = way == 3 ? l : SortPlan(l);
            FillOrg();
        }

        static List<MoveItem> SortPlan(List<MoveItem> l) { return l.OrderBy(i => i.Group, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.From, StringComparer.CurrentCultureIgnoreCase).ToList(); }

        void Tick(MoveItem m, bool on) { m.Checked = on; if (orgMode != 0) return; if (on) orgOff.Remove(m.From); else orgOff.Add(m.From); }

        void PlanMove()
        {
            ++orgGen;
            orgBusy = false;
            string to = MoveTarget();
            plan = new List<MoveItem>();
            if (to != null)
            {
                orgTargetBtn.Say(L.F("搬到 {0}", L.Drive(to)) + "  ▾");
                FlowOrg();
                string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                foreach (var f in (moveCustom ?? MoveCandidates(orgKind)).Where(f => !f.Path.StartsWith(to, StringComparison.OrdinalIgnoreCase)))
                {
                    string root = Path.GetPathRoot(f.Path), rel = Util.IsUnder(f.Path, prof) ? f.Path.Substring(prof.Length).TrimStart('\\') : f.Path.Substring(root.Length);
                    plan.Add(new MoveItem { From = f.Path, To = Path.Combine(moveRoot = Path.Combine(to, L.F("从 {0} 盘搬来", root.TrimEnd('\\', ':').Substring(Math.Max(0, root.TrimEnd('\\', ':').Length - 1)))), rel), Size = f.Size, Why = L.F("{0}没改动", JunkItem.Ago((int)(DateTime.Now - f.Modified).TotalDays)) });
                }
            }
            FillOrg();
        }

        /// <summary>从空间页选好文件再过来。</summary>
        void MoveFiles(List<FileStat> sel)
        {
            var ok = sel.Where(Personal).ToList();
            if (ok.Count == 0) { Dlg.Info(this, L.T("不能搬这些"), sel.Count == 0 ? L.T("请在「文件」里选择具体的文件。") : L.T("它们属于系统、程序、游戏或代码项目，搬走后会打不开。")); return; }
            string to = MoveTarget();
            if (to != null && ok.All(f => f.Path.StartsWith(to, StringComparison.OrdinalIgnoreCase))) { Dlg.Info(this, L.F("已经在{0}了", L.Drive(to)), L.T("这里用来给系统盘腾空间，选中的文件不用再搬。")); return; }
            orgMode = 2;
            moveCustom = ok;
            Go(POrg);
        }

        async void FindDups()
        {
            if (scan == null) { Dlg.Info(this, L.T("先检查磁盘"), scanning ? L.T("磁盘正在检查，完成后再查找重复文件。") : L.T("到「首页」点「检查」，完成后再查找重复文件。")); return; }
            // 1 MB 以下只比较文档、桌面、下载里的文档：其他地方的小文件常是成套的，重复是正常的
            var files = scan.Drives.SelectMany(d => d.Files).Where(f => Personal(f) && (f.Size >= DiskScan.MinFile || f.Ctx == 2 || f.Cat == 3 && f.Area == DiskStats.AUser) && f.Path.IndexOf(@"\steamapps\", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            SetBusy(true, L.T("正在比较文件…"));
            CancellationToken tk = cts.Token;
            try { dups = await Task.Run(() => DupFinder.Find(files, Report, tk)); SetBusy(false, ""); }
            catch (OperationCanceledException) { SetBusy(false, L.T("已取消")); }
            catch (Exception ex) { SetBusy(false, L.F("没有完成：{0}", ex.Message)); }
            FillOrg();
        }

        void FillOrg()
        {
            orgRows.Clear();
            if (orgMode == 1)
            {
                if (dups != null)
                    foreach (var d in dups)
                    {
                        orgRows.Add(new OrgGroup { Text = NameOf(d.Files[0].F.Path) + "  ·  " + L.F("{0} 份", d.Files.Count) });
                        foreach (var f in d.Files) orgRows.Add(f);
                    }
            }
            else if (orgMode == 2) orgRows.AddRange(plan);
            else
                foreach (var g in plan.GroupBy(p => p.Group))
                {
                    orgRows.Add(new OrgGroup { Text = (orgWay == 3 ? g.Key : L.F("文件夹「{0}」", g.Key)) + "  ·  " + L.F("{0} 个", g.Count()), Items = g.ToList() });
                    orgRows.AddRange(g);
                }
            orgList.EmptyText = orgBusy ? L.T("正在读取…") : orgMode == 0 ? (orgBlocked != null ? "" : orgWay == 3 && loose.Sum() > 0 ? L.T("这里的文件已经在合适的系统文件夹里，或者没有对应的系统文件夹") : L.T("这里没有散放的文件")) : orgMode == 1 ? (dups == null ? "" : L.T("没有找到重复文件")) : scan == null ? "" : L.T("没有合适的文件");
            orgList.SetCount(orgRows.Count);
            orgList.Fit();
            UpdateOrgHead();
        }

        void UpdateOrgHead()
        {
            orgUndo.Enabled = !isBusy;
            OrgButtons();
            int n = 0;
            long size = 0;
            if (orgMode == 1) { if (dups != null) foreach (var f in dups.SelectMany(d => d.Files).Where(f => f.Checked)) { n++; size += f.F.Size; } }
            else foreach (var m in plan.Where(p => p.Checked)) { n++; size += m.Size; }
            orgHead.Toggle(orgDo, n > 0);
            orgDo.Say(orgMode == 1 ? L.T("移到恢复区") : L.F(orgMode == 2 ? L.T("搬走 {0} 个") : L.T("移动 {0} 个"), n));
            string note = orgNote;
            orgNote = null;
            orgShown = note;
            bool back = orgBack;      // 刚撤销完：主按钮仍是「移动」，不是「看下一步」
            if (note != null) orgBack = false;
            orgHead.Toggle(orgNext, note != null && !back);
            orgHead.Toggle(orgOne, note == null && n == 0 && orgMode == 1 && dups != null && dups.Count > 0);
            if (note != null && !back) orgHead.Toggle(orgDo, false);
            if (note != null) { orgHead.Set(L.T("完成"), "", note); return; }
            if (orgMode == 0)
            {
                if (orgBlocked != null) orgHead.Set(L.T("不能整理这个文件夹"), "", orgBlocked);
                else if (plan.Count == 0) orgHead.Set(L.T("整理文件"), "", L.T("把散放的文件分到文件夹里。先看清单，确认后才移动，随时可以撤销。"));
                else orgHead.Set(L.T("散放的文件"), L.F("{0} 个", plan.Count), Sorter.ModeTips[orgWay] + L.F("共 {0} 个文件夹，不动原有的子文件夹。", plan.Select(p => p.Group).Distinct().Count()));
            }
            else if (orgMode == 1)
            {
                if (dups == null) orgHead.Set(L.T("重复文件"), "", L.T("查找内容完全相同的个人文件。不看程序、游戏和代码项目。"));
                else if (dups.Count == 0) orgHead.Set(L.T("没有重复文件"), "", L.T("个人文件里没有内容相同的。"));
                else orgHead.Set(size > 0 ? L.T("可以省出") : L.T("重复文件"), size > 0 ? OverviewView.Short(size) : L.F("{0} 组", dups.Count), size == 0 ? L.T("名字不同，没有替你勾选。可以逐个勾，或点「每组只留一份」。") : L.F("{0} 组内容相同，每组留一份。范围：1 MB 以上的个人文件，和桌面、文档、下载里的文档。", dups.Count));
            }
            else
            {
                string to = MoveTarget();
                if (to == null) orgHead.Set(L.T("只有一个磁盘"), "", L.T("没有其他磁盘可以搬。"));
                else if (scan == null) orgHead.Set(L.T("搬到其他磁盘"), "", scanning ? L.T("正在检查磁盘，完成后列出合适的文件。") : L.T("先到「首页」检查磁盘。"));
                else if (plan.Count == 0) orgHead.Set(L.T("没有需要搬的"), "", L.T("系统盘里没有半年以上没改动的这类大文件。"));
                else orgHead.Set(L.T("可以给系统盘腾出"), OverviewView.Short(size), L.T("搬走后，剪辑软件这类记住位置的程序要重新选文件。可以撤销。"));
            }
        }

        void OrgRun()
        {
            if (orgMode == 1) RunDups(); else RunMove();
        }

        async void RunMove()
        {
            var sel = plan.Where(p => p.Checked).ToList();
            if (sel.Count == 0) return;
            bool far = orgMode == 2;
            long size = sel.Sum(p => p.Size);
            string where = far ? MoveTarget() : null, text;
            if (far)
            {
                long free = 0;
                try { free = new DriveInfo(where).AvailableFreeSpace; } catch { }
                if (free < size + (1L << 30)) { Dlg.Info(this, L.T("空间不够"), L.F("{0}只剩 {1}，要搬的有 {2}。请少选几个。", L.DriveCap(where), OverviewView.Short(free), OverviewView.Short(size))); return; }
                text = L.F("放到 {0}，保持原来的文件夹结构。\n每个文件复制后逐字节核对，一致才删除原来的。", moveRoot);
            }
            else text = L.F("{0}\n\n不覆盖同名文件，可以撤销。", string.Join("\n", sel.GroupBy(p => p.Group).Select(g => L.F("· {0}　{1}", g.Key, L.F(L.T("{0} 个"), g.Count()))).ToArray()));
            if (!Dlg.Ask(this, L.F(far ? L.T("搬走 {0} 个文件？") : L.T("移动 {0} 个文件？"), sel.Count), text, far ? L.T("搬走") : L.T("移动"), false)) return;
            Change(L.T("正在移动…"));
            CancellationToken tk = cts.Token;
            string label = far ? L.T("搬到其他磁盘") : L.F("整理「{0}」", orgName);
            MoveResult r = null;
            string err = null;
            try { r = await Task.Run(() => Mover.Run(sel, label, Report, tk)); } catch (Exception ex) { err = ex.Message; }
            SetBusy(false, "");
            if (r == null) { Dlg.Info(this, L.T("没有完成"), err); SetOrgMode(orgMode); return; }
            Forget(r.Gone);
            moveCustom = null;
            if (scan != null) { ScanChanged(); RunScan(); }     // 文件换了地方，在后台重新检查
            orgNote = L.F("{0}。点「撤销」可以放回原处。", (r.Canceled ? L.T("已取消，") : "") + L.F(far ? L.T("搬走 {0} 个文件") : L.T("移动 {0} 个文件"), r.Done) + (r.Failed.Count > 0 ? L.F("，{0} 个没有移动", r.Failed.Count) : ""));
            if (r.Done > 0) StepDone(far ? "move" : "sort", r.Done);
            loose = await Task.Run(() => LooseFiles(pc));
            FolderChips();
            string note = orgNote;
            SetOrgMode(orgMode);
            if (orgNote == null && orgMode == 0) orgNote = note;       // 重新读取文件夹后标题会刷新一次，结论保留到那之后
            if (r.Failed.Count > 0) Dlg.Info(this, L.F("有 {0} 个没有移动", r.Failed.Count), string.Join("\n", r.Failed.Take(12)));
        }

        async void RunDups()
        {
            var groups = dups.Where(d => d.Files.Any(f => f.Checked)).ToList();
            int n = groups.Sum(d => d.Files.Count(f => f.Checked));
            long size = groups.Sum(d => d.Save);
            if (n == 0) return;
            if (!Dlg.Ask(this, L.F("处理 {0} 个重复文件？", n), L.F("共 {0}，每组都会留一份。\n先逐字节核对，内容完全相同才移到恢复区；{1} 天内可恢复，之后自动删除并释放空间。", OverviewView.Short(size), Quarantine.RetainDays), L.T("移到恢复区"), true)) return;
            Change(L.T("正在核对…"));
            CancellationToken tk = cts.Token;
            var gone = new List<KeyValuePair<string, long>>();
            int diff = 0, busy = 0;
            string err = null;
            await Task.Run(delegate
            {
                Quarantine.Session q = null;
                try
                {
                    foreach (var g in groups)
                    {
                        string keep = g.Files.First(f => !f.Checked).F.Path;
                        foreach (var f in g.Files.Where(x => x.Checked).ToList())
                        {
                            if (tk.IsCancellationRequested) return;
                            Report(L.F("正在核对：{0}", NameOf(f.F.Path)));
                            bool same;
                            try { same = File.Exists(keep) && Mover.Same(keep, f.F.Path); } catch { busy++; continue; }
                            if (!same) { diff++; continue; }
                            if (q == null) q = Quarantine.Begin(L.T("重复文件"));
                            if (q.Move(f.F.Path, f.F.Size)) { gone.Add(new KeyValuePair<string, long>(f.F.Path, f.F.Size)); g.Files.Remove(f); } else busy++;
                        }
                    }
                }
                catch (Exception ex) { err = ex.Message; }
                finally { if (q != null) { if (q.Count > 0) q.Finish(null); else q.Discard(); } }
            });
            SetBusy(false, "");
            dups.RemoveAll(d => d.Files.Count < 2);
            Forget(gone);
            ScanChanged();
            orgNote = L.F("{0} 个重复文件（{1}）已移到恢复区。", gone.Count, OverviewView.Short(gone.Sum(k => k.Value))) + (diff > 0 ? L.F("{0} 个核对后发现内容不同，没有动。", diff) : "") + (busy > 0 ? L.F("{0} 个正在使用，没有动。", busy) : "") + (err ?? "");
            quarBytes += gone.Sum(k => k.Value);
            LoadQuarSys();
            if (gone.Count > 0) { StepDone("dup", gone.Count); UpdateHome(); }
            FillOrg();
        }

        void ShowUndo()
        {
            if (orgMode == 1) { quarNewest = true; Go(PQuar); return; }
            var logs = Mover.Logs();
            if (logs.Count == 0) { Dlg.Info(this, L.T("没有可以撤销的"), L.T("整理或搬走文件之后，可以在这里放回原处。")); return; }
            var m = NewMenu();
            foreach (var l in logs.Take(12))
            {
                var log = l;
                m.Items.Add(new ToolStripMenuItem(l.When.ToString(L.T("M 月 d 日 HH:mm")) + "  " + l.Label + "  ·  " + L.F("{0} 个", l.Pairs.Count), null, delegate { UndoMove(log); }) { ForeColor = Theme.Text });
            }
            m.Show(orgUndo, new Point(orgUndo.Width, orgUndo.Height + S(4)), ToolStripDropDownDirection.BelowLeft);
        }

        async void UndoMove(MoveLog l)
        {
            var chain = Mover.After(l);
            string when = l.When.ToString(L.T("M 月 d 日 HH:mm")) + "  ·  " + l.Label;
            if (!Dlg.Ask(this, L.F("把 {0} 个文件放回原处？", l.Pairs.Count), chain.Count == 0 ? when : when + "\n\n" + L.F("其中一些文件后来又整理过，会先撤销后面的 {0} 次：\n{1}", chain.Count, string.Join("\n", chain.Select(c => "· " + c.When.ToString(L.T("M 月 d 日 HH:mm")) + "  " + c.Label).ToArray())), L.T("放回"), false)) return;
            chain.Add(l);
            Change(L.T("正在放回…"));
            var failed = await Task.Run(() => { var bad = new List<string>(); foreach (var c in chain) try { bad.AddRange(Mover.Undo(c, Report)); } catch (Exception ex) { bad.Add(ex.Message); } return bad; });
            SetBusy(false, "");
            if (scan != null) RunScan();
            orgNote = L.F("放回了 {0} 个文件。", chain.Sum(c => c.Back));
            orgBack = true;
            foreach (var c in chain) StepBack(c.Pairs.Any(p => !string.Equals(Path.GetPathRoot(p[0]), Path.GetPathRoot(p[1]), StringComparison.OrdinalIgnoreCase)) ? "move" : "sort", c.Back);
            loose = await Task.Run(() => LooseFiles(pc));
            FolderChips();
            string note = orgNote;
            SetOrgMode(orgMode);
            if (orgNote == null && orgMode == 0) { orgNote = note; orgBack = true; }
            if (failed.Count > 0) Dlg.Info(this, L.F("有 {0} 个没有放回", failed.Count), string.Join("\n", failed.Take(12)));
        }
    }
}
