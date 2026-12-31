using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GeekCleaner
{
    /// <summary>恢复区里的一批内容（一次卸载或一次清理）。同一批可能分布在多个磁盘上。</summary>
    class QBatch
    {
        public string Name, Label, RegBackup;
        public DateTime Created;
        public List<string> Dirs = new List<string>();          // 每个磁盘上的批次目录
        public List<string[]> Entries = new List<string[]>();   // { 批次目录, 编号, 原路径 }
        public List<string[]> Actions = new List<string[]>();   // { 批次目录, 类型, 参数1, 参数2, 备份文件 }：注册表、任务、hosts 等改动的备份
        public long Size;
        public int AgeDays { get { return Math.Max(0, (int)(DateTime.Now - Created).TotalDays); } }
    }

    /// <summary>
    /// 恢复区：要删除的文件和文件夹先“移动”到同一磁盘的 X:\GeekCleaner.Quarantine\ 下（同盘移动只是改名，瞬间完成，
    /// 不复制数据），保留 RetainDays 天后才真正删除；期间可以一键恢复到原位置（连同注册表备份）。
    /// </summary>
    static class Quarantine
    {
        public const string FolderName = "GeekCleaner.Quarantine";
        public static int RetainDays { get { return Prefs.KeepDays; } }

        public static string RootOf(string anyPath)
        {
            string root = Path.GetPathRoot(anyPath);
            return string.IsNullOrEmpty(root) ? null : Path.Combine(root, FolderName);
        }

        public static IEnumerable<string> AllRoots()
        {
            foreach (string d in Util.FixedDrives())
            {
                string r = Path.Combine(d, FolderName);
                if (Directory.Exists(r)) yield return r;
            }
        }

        /// <summary>一次隔离操作。用法：var s = Quarantine.Begin("樱姬"); s.Move(path) …; s.Finish(regBackup)。</summary>
        public class Session
        {
            readonly string name, label;
            readonly Dictionary<string, string> batchDirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, StringBuilder> manifests = new Dictionary<string, StringBuilder>(StringComparer.OrdinalIgnoreCase);
            int seq;
            string metaBatch;
            readonly List<string[]> acts = new List<string[]>();
            public string Name { get { return name; } }
            public long Moved;
            public int Count;

            public Session(string label)
            {
                this.label = label ?? "";
                string safe = Regex.Replace(this.label, @"[^\w\-\. ]", "_").Trim();
                if (safe.Length > 40) safe = safe.Substring(0, 40);
                name = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + safe;
            }

            string BatchDir(string path)
            {
                string qroot = RootOf(path);
                string d;
                if (batchDirs.TryGetValue(qroot, out d)) return d;
                d = Path.Combine(qroot, name);
                if (!Directory.Exists(qroot))
                {
                    var di = Directory.CreateDirectory(qroot);
                    try { di.Attributes |= FileAttributes.Hidden; } catch { }
                    try
                    {
                        File.WriteAllText(Path.Combine(qroot, L.T("说明 README.txt")),
                            L.F("这里是 GeekCleaner 的恢复区：卸载残留和需要确认的垃圾文件先移到这里，保留 {0} 天后自动删除。\r\n在 GeekCleaner 里点「恢复区」可以把它们恢复到原位置，或立即永久删除。\r\nGeekCleaner quarantine: removed items are kept here for {1} days and can be restored from the app.\r\n", RetainDays, RetainDays),
                            Encoding.UTF8);
                    }
                    catch { }
                }
                Directory.CreateDirectory(d);
                batchDirs[qroot] = d;
                manifests[d] = new StringBuilder();
                return d;
            }

            /// <summary>把文件或文件夹移入恢复区。成功返回 true，size 为它的大小。</summary>
            public bool Move(string path, long size)
            {
                string bd;
                try { bd = BatchDir(path); } catch { return false; }
                string id = (++seq).ToString("0000");
                string dest = Path.Combine(bd, id);
                bool isDir = Directory.Exists(path);
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (isDir) Directory.Move(path, dest); else File.Move(path, dest);
                        manifests[bd].Append(id).Append('\t').Append(path).Append("\r\n");
                        WriteManifest(bd);
                        Moved += Math.Max(0, size);
                        Count++;
                        return true;
                    }
                    catch
                    {
                        if (attempt == 0) { Force.GrantFull(path, isDir); try { File.SetAttributes(path, isDir ? FileAttributes.Directory : FileAttributes.Normal); } catch { } }
                    }
                }
                return false;
            }

            /// <summary>
            /// 整个文件夹移不动时逐个移：能移的立刻移入恢复区，被占用的登记到“重启时移入恢复区”，照样可以恢复。
            /// </summary>
            public void MovePieces(string path, ref int pending, ref int stuck)
            {
                bool link = false;
                try { link = (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; } catch { }
                if (Directory.Exists(path) && !link)
                {
                    string[] kids;
                    try { kids = Directory.GetFileSystemEntries(path); } catch { stuck++; return; }
                    int p0 = pending, s0 = stuck;
                    foreach (string k in kids)
                    {
                        long sz = 0;
                        try { sz = Directory.Exists(k) ? Util.DirSize(k, System.Threading.CancellationToken.None) : new FileInfo(k).Length; } catch { }
                        if (!Move(k, sz)) MovePieces(k, ref pending, ref stuck);
                    }
                    if (stuck > s0) return;
                    // 只删空文件夹；里面还有等待重启的文件时，把它也排在后面
                    try { if (pending == p0) { Directory.Delete(path, false); return; } } catch { }
                    if (!Native.MoveFileEx(path, null, 4)) stuck++;
                    else if (pending == p0) pending++;
                    return;
                }
                if (!File.Exists(path) && !link) return;
                try
                {
                    string bd = BatchDir(path), id = (++seq).ToString("0000");
                    if (!Native.MoveFileEx(path, Path.Combine(bd, id), 4)) { stuck++; return; }
                    manifests[bd].Append(id).Append('\t').Append(path).Append("\r\n");
                    WriteManifest(bd);
                    pending++;
                }
                catch { stuck++; }
            }

            /// <summary>放备份的目录（在系统盘的批次目录里）。</summary>
            public string Meta()
            {
                if (metaBatch == null) metaBatch = BatchDir(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                string m = Path.Combine(metaBatch, "_meta");
                if (!Directory.Exists(m)) Directory.CreateDirectory(m);
                return m;
            }

            public string NewMeta(string ext) { return Path.Combine(Meta(), (++seq).ToString("0000") + "." + ext); }

            /// <summary>登记一份备份：type 是 reg / task / mod / cert / wmi，恢复时按类型处理。</summary>
            public void Act(string type, string a, string b, string file)
            {
                acts.Add(new[] { type, a, b, Path.GetFileName(file) });
                File.WriteAllText(Path.Combine(Meta(), "actions.txt"), string.Join("\r\n", acts.Select(x => string.Join("\t", x))), Encoding.UTF8);
            }

            public bool HasAct(string type, string a) { return acts.Any(x => x[0] == type && string.Equals(x[1], a, StringComparison.OrdinalIgnoreCase)); }

            /// <summary>还没有移动任何文件时放弃这个批次。</summary>
            public void Discard()
            {
                if (Count > 0) { Finish(null); return; }
                var b = new QBatch();
                b.Dirs.AddRange(batchDirs.Values);
                Purge(b, null);
            }

            void WriteManifest(string bd)
            {
                File.WriteAllText(Path.Combine(bd, "manifest.txt"), manifests[bd].ToString(), Encoding.UTF8);
            }

            public void Finish(string regBackup)
            {
                foreach (string bd in batchDirs.Values)
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(bd, "info.txt"),
                            "label\t" + label + "\r\ncreated\t" + DateTime.Now.ToString("o") + "\r\nreg\t" + (regBackup ?? "") + "\r\n", Encoding.UTF8);
                    }
                    catch { }
                }
            }
        }

        public static Session Begin(string label) { return new Session(label); }

        /// <summary>列出所有批次（按时间倒序）。</summary>
        public static List<QBatch> List()
        {
            var map = new Dictionary<string, QBatch>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in AllRoots())
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); } catch { continue; }
                foreach (string bd in dirs)
                {
                    string name = Path.GetFileName(bd);
                    QBatch b;
                    if (!map.TryGetValue(name, out b))
                    {
                        b = new QBatch { Name = name, Label = name.Length > 16 ? name.Substring(16) : name };
                        DateTime t;
                        if (!DateTime.TryParseExact(name.Length >= 15 ? name.Substring(0, 15) : "", "yyyyMMdd_HHmmss", null,
                                System.Globalization.DateTimeStyles.None, out t)) t = Directory.GetCreationTime(bd);
                        b.Created = t;
                        map[name] = b;
                    }
                    b.Dirs.Add(bd);
                    try
                    {
                        string info = Path.Combine(bd, "info.txt");
                        if (File.Exists(info))
                            foreach (string line in File.ReadAllLines(info, Encoding.UTF8))
                            {
                                string[] kv = line.Split('\t');
                                if (kv.Length < 2) continue;
                                if (kv[0] == "label" && kv[1].Length > 0) b.Label = kv[1];
                                else if (kv[0] == "reg" && kv[1].Length > 0) b.RegBackup = kv[1];
                            }
                        string man = Path.Combine(bd, "manifest.txt");
                        if (File.Exists(man))
                            foreach (string line in File.ReadAllLines(man, Encoding.UTF8))
                            {
                                int tab = line.IndexOf('\t');
                                if (tab > 0) b.Entries.Add(new[] { bd, line.Substring(0, tab), line.Substring(tab + 1) });
                            }
                        string act = Path.Combine(bd, "_meta", "actions.txt");
                        if (File.Exists(act))
                            foreach (string line in File.ReadAllLines(act, Encoding.UTF8))
                            {
                                string[] p = line.Split('\t');
                                if (p.Length == 4) b.Actions.Add(new[] { bd, p[0], p[1], p[2], Path.Combine(bd, "_meta", Path.GetFileName(p[3])) });
                            }
                    }
                    catch { }
                }
            }
            foreach (var b in map.Values)
                foreach (string bd in b.Dirs)
                    b.Size += Util.DirSize(bd, System.Threading.CancellationToken.None);
            return map.Values.OrderByDescending(b => b.Created).ToList();
        }

        /// <summary>
        /// 恢复到原位置；原位置已有同名内容的跳过。only 不为 null 时只恢复这几个文件（单项恢复，不动注册表）。
        /// 返回未能恢复的说明。
        /// </summary>
        public static List<string> Restore(QBatch b, bool importReg, ICollection<string[]> only)
        {
            var failed = new List<string>();
            var done = new List<string[]>();
            foreach (var e in b.Entries)
            {
                if (only != null && !only.Contains(e)) continue;
                string src = Path.Combine(e[0], e[1]), dst = e[2];
                try
                {
                    if (!File.Exists(src) && !Directory.Exists(src))
                    {
                        // 登记了“重启后移走”但还没重启：文件仍在原处
                        if (File.Exists(dst) || Directory.Exists(dst)) failed.Add(L.F("{0}  （正等待重启时移走，请重启后再恢复）", dst));
                        else done.Add(e);
                        continue;
                    }
                    if (File.Exists(dst) || Directory.Exists(dst)) { failed.Add(L.F("{0}  （原位置已存在同名内容，未覆盖）", dst)); continue; }
                    string parent = Path.GetDirectoryName(dst);
                    if (parent != null) Directory.CreateDirectory(parent);
                    if (Directory.Exists(src)) Directory.Move(src, dst); else File.Move(src, dst);
                    done.Add(e);
                }
                catch (Exception ex) { failed.Add(L.F("{0}  （{1}）", dst, ex.Message.Trim())); }
            }
            if (only != null)
            {
                foreach (var e in done) b.Entries.Remove(e);
                foreach (string bd in done.Select(e => e[0]).Distinct().ToList())
                    try { File.WriteAllText(Path.Combine(bd, "manifest.txt"), string.Concat(b.Entries.Where(e => e[0] == bd).Select(e => e[1] + "\t" + e[2] + "\r\n")), Encoding.UTF8); } catch { }
                if (b.Entries.Count == 0 && b.Actions.Count == 0 && b.RegBackup == null) Purge(b, null);
                return failed;
            }
            if (importReg)
            {
                if (b.RegBackup != null && File.Exists(b.RegBackup) && Util.RunWait("reg.exe", "import \"" + b.RegBackup + "\"", true) != 0)
                    failed.Add(L.F("注册表备份导入失败: {0}", b.RegBackup));
                foreach (var a in b.Actions)
                {
                    string err;
                    try { err = Undo(a); } catch (Exception ex) { err = ex.Message.Trim(); }
                    if (err != null) failed.Add(L.F("{0}  （{1}）", (a[2].Length > 0 ? a[2] : L.T("注册表")), err));
                }
            }
            if (failed.Count == 0) Purge(b, null);
            return failed;
        }

        static string Undo(string[] a)
        {
            string file = a[4];
            if (!File.Exists(file)) return L.T("备份文件不见了");
            switch (a[1])
            {
                case "reg": return Util.RunWait("reg.exe", "import \"" + file + "\"", true) == 0 ? null : L.T("注册表导入失败");
                case "task": return Util.RunWait("schtasks.exe", "/create /tn \"" + a[2] + "\" /xml \"" + file + "\" /f", true) == 0 ? null : L.T("计划任务恢复失败");
                case "wmi": return Util.RunWait("mofcomp.exe", "\"" + file + "\"", true) == 0 ? null : L.T("WMI 恢复失败");
                case "cert": Sys.SetCert(a[2], File.ReadAllBytes(file), true); return null;
                case "mod": File.Copy(file, a[2], true); return null;
                default: return L.T("不认识的备份类型");
            }
        }

        /// <summary>永久删除一批。</summary>
        public static long Purge(QBatch b, List<string> failed)
        {
            long freed = 0;
            var f = failed ?? new List<string>();
            foreach (string bd in b.Dirs)
            {
                // 只删恢复区里的批次目录
                if (!string.Equals(Path.GetFileName(Path.GetDirectoryName(bd)), FolderName, StringComparison.OrdinalIgnoreCase)) continue;
                freed += Util.DeleteTree(bd, f, false);
            }
            foreach (string root in AllRoots().ToList())
            {
                try
                {
                    if (Directory.GetDirectories(root).Length == 0)
                    {
                        foreach (string file in Directory.GetFiles(root)) File.Delete(file);
                        Directory.Delete(root, false);
                    }
                }
                catch { }
            }
            return freed;
        }

        /// <summary>永久抹除：连同旧版本存放在 Backups 里的注册表备份一起删除，不留可恢复的内容。</summary>
        public static long Erase(QBatch b)
        {
            long freed = Purge(b, null);
            try { if (b.RegBackup != null && Util.IsUnder(b.RegBackup, Util.Norm(Util.BackupRoot)) && File.Exists(b.RegBackup)) File.Delete(b.RegBackup); } catch { }
            return freed;
        }

        /// <summary>删除超过保留期的批次，返回释放的字节数。</summary>
        public static long PurgeExpired()
        {
            long freed = 0;
            foreach (var b in List())
                if ((DateTime.Now - b.Created).TotalDays > RetainDays) freed += Purge(b, null);
            return freed;
        }
    }
}
