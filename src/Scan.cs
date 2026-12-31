using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace GeekCleaner
{
    /// <summary>快速列目录：一次系统调用取一大批条目，名称、大小、时间都在里面，不再逐个打开文件。只读。</summary>
    static class FastDir
    {
        public struct Ent
        {
            public string Name;
            public FileAttributes Attr;
            public long Size, Write, Access, Id;     // Id：NTFS 文件编号，同一份数据的几个硬链接编号相同
            public bool IsDir { get { return (Attr & FileAttributes.Directory) != 0; } }
            public bool IsLink { get { return (Attr & FileAttributes.ReparsePoint) != 0; } }
            public DateTime Modified { get { return ToTime(Write); } }
            public DateTime Later { get { return ToTime(Math.Max(Write, Access)); } }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string name, int level, IntPtr data, int op, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool FindNextFileW(IntPtr h, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSizeW(string name, out uint high);
        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr h);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(IntPtr h, int cls, IntPtr buf, int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        const int BufSize = 1 << 16;
        [ThreadStatic] static IntPtr shared;    // 每个扫描线程一块，随线程数固定

        static DateTime ToTime(long ft) { try { return DateTime.FromFileTime(ft); } catch { return DateTime.MinValue; } }
        static long Read64(IntPtr p, int lo) { return ((long)Marshal.ReadInt32(p, lo + 4) << 32) | (uint)Marshal.ReadInt32(p, lo); }

        // 稀疏、压缩、只在云端的文件：看上去的大小和真正占用的磁盘空间不同，按占用算
        const int Partial = 0x200 | 0x800 | 0x1000 | 0x400000;
        static long OnDisk(string path, long len)
        {
            uint hi, lo = GetCompressedFileSizeW(path, out hi);
            if (lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return len;
            return Math.Min(len, ((long)hi << 32) | lo);
        }

        /// <summary>列出一个目录的直接子项。没有权限或不存在时返回 false。</summary>
        public static bool List(string dir, List<Ent> into)
        {
            into.Clear();
            string full = (dir.StartsWith("\\\\") ? dir : "\\\\?\\" + dir).TrimEnd('\\') + "\\";
            IntPtr h = CreateFileW(full, 1, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (h == new IntPtr(-1)) return ListOld(full + "*", into);
            try
            {
                if (shared == IntPtr.Zero) shared = Marshal.AllocHGlobal(BufSize);
                bool any = false;
                while (GetFileInformationByHandleEx(h, 10, shared, BufSize))     // FileIdBothDirectoryInfo
                {
                    any = true;
                    long p = shared.ToInt64();
                    while (true)
                    {
                        var e = new IntPtr(p);
                        int next = Marshal.ReadInt32(e, 0), len = Marshal.ReadInt32(e, 60) / 2;
                        string n = Marshal.PtrToStringUni(new IntPtr(p + 104), len);
                        if (n != "." && n != "..")
                        {
                            var a = (FileAttributes)Marshal.ReadInt32(e, 56);
                            long size = Marshal.ReadInt64(e, 40);
                            if (((int)a & Partial) != 0 && (a & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 && size > 0) size = OnDisk(full + n, size);
                            into.Add(new Ent { Name = n, Attr = a, Access = Marshal.ReadInt64(e, 16), Write = Marshal.ReadInt64(e, 24), Size = size, Id = Marshal.ReadInt64(e, 96) });
                        }
                        if (next == 0) break;
                        p += next;
                    }
                }
                if (any || Marshal.GetLastWin32Error() == 18) return true;
            }
            finally { CloseHandle(h); }
            return ListOld(full + "*", into);       // 少数文件系统（网络盘等）不支持上面的方式
        }

        static bool ListOld(string q, List<Ent> into)
        {
            into.Clear();
            IntPtr buf = Marshal.AllocHGlobal(700);     // WIN32_FIND_DATAW = 592 字节
            try
            {
                IntPtr f = FindFirstFileExW(q, 1, buf, 0, IntPtr.Zero, 2);
                if (f == new IntPtr(-1)) return false;
                try
                {
                    do
                    {
                        string n = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 44));
                        if (n == "." || n == "..") continue;
                        var a = (FileAttributes)Marshal.ReadInt32(buf, 0);
                        long len = ((long)Marshal.ReadInt32(buf, 28) << 32) | (uint)Marshal.ReadInt32(buf, 32);
                        if (((int)a & Partial) != 0 && (a & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 && len > 0) len = OnDisk(q.Substring(0, q.Length - 1) + n, len);
                        into.Add(new Ent
                        {
                            Name = n, Attr = a, Access = Read64(buf, 12), Write = Read64(buf, 20),
                            Size = len
                        });
                    }
                    while (FindNextFileW(f, buf));
                }
                finally { FindClose(f); }
                return true;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public static long Size(string dir, CancellationToken ct, out long files) { DateTime t; return Size(dir, ct, out files, out t); }

        /// <param name="newest">里面最近一次改动的文件的时间；没有文件时是 MinValue。</param>
        public static long Size(string dir, CancellationToken ct, out long files, out DateTime newest)
        {
            long last = 0;
            long total = 0;
            files = 0;
            var stack = new Stack<string>();
            var l = new List<Ent>();
            FileIds ids = FileIds.For(dir);
            stack.Push(dir);
            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                string d = stack.Pop();
                if (!List(d, l)) continue;
                foreach (var e in l)
                {
                    if (e.IsLink) continue;
                    if (e.IsDir) stack.Push(d.TrimEnd('\\') + "\\" + e.Name); else { files++; if (e.Write > last) last = e.Write; if (e.Size > 0 && (ids == null || ids.Add(e.Id))) total += e.Size; }
                }
            }
            newest = last == 0 ? DateTime.MinValue : ToTime(last);
            return total;
        }
    }

    /// <summary>记住见过的文件编号，硬链接只算一次空间。分段加锁的开放寻址表，百万个文件约占 20 MB。</summary>
    class FileIds
    {
        class Part { public long[] T = new long[64]; public int N; }
        readonly Part[] parts = Enumerable.Range(0, 64).Select(i => new Part()).ToArray();

        /// <summary>只有 NTFS 的编号可靠；其他文件系统返回 null，不去重。</summary>
        public static FileIds For(string path)
        {
            try { return new DriveInfo(System.IO.Path.GetPathRoot(path)).DriveFormat == "NTFS" ? new FileIds() : null; } catch { return null; }
        }

        /// <summary>第一次见到返回 true。</summary>
        public bool Add(long id)
        {
            if (id == 0) return true;
            ulong h = (ulong)id * 0x9E3779B97F4A7C15UL;
            var p = parts[h >> 58];
            lock (p)
            {
                if (p.N * 3 >= p.T.Length * 2)
                {
                    var old = p.T;
                    p.T = new long[old.Length * 2];
                    foreach (long x in old) if (x != 0) Put(p.T, x, (ulong)x * 0x9E3779B97F4A7C15UL);
                }
                if (!Put(p.T, id, h)) return false;
                p.N++;
                return true;
            }
        }

        static bool Put(long[] t, long id, ulong h)
        {
            int m = t.Length - 1, i = (int)(h >> 8) & m;
            while (t[i] != 0) { if (t[i] == id) return false; i = (i + 1) & m; }
            t[i] = id;
            return true;
        }
    }

    /// <summary>文件夹树的一个节点。只记到第 DiskScan.TreeDepth 层，更深的在点进去时再算。</summary>
    class FNode
    {
        public FNode Parent;
        public string Name;
        public int Depth;
        public long Size, Files;
        public List<FNode> Kids;
        public string Path { get { return Parent == null ? Name : Parent.Path.TrimEnd('\\') + "\\" + Name; } }
    }

    class FileStat
    {
        public string Path;
        public long Size;
        public DateTime Modified;
        public byte Cat, Area;
        public sbyte Ctx;   // 与 JunkScanner 相同：0 普通，1 程序 / 游戏，2 个人文件夹，3 代码项目，-1 不参与甄别
        public int Age { get { return DiskStats.AgeOf((DateTime.Now - Modified).TotalDays); } }
    }

    /// <summary>一个磁盘（或几个磁盘合并后）的统计。</summary>
    class DiskStats
    {
        public const int AWin = 0, AApp = 1, AUser = 2, AOther = 3;
        public string Root;
        public long Total, Free, Bytes, FileCount, DirCount;
        public long[] CatSize = new long[FileCats.Count], CatCount = new long[FileCats.Count];
        public long[] AgeSize = new long[5], AgeCount = new long[5];
        public long[] Area = new long[4];
        public List<FileStat> Files = new List<FileStat>();     // 1 MB 以上的文件，以及全部个人文档
        public FNode Tree;
        public List<DiskStats> Parts = new List<DiskStats>();
        public DateTime When = DateTime.Now;
        public FileIds Ids;     // 扫描时用，几个线程共用一份
        public long Used { get { return Total - Free; } }

        public static int AgeOf(double days) { return days < 30 ? 0 : days < 180 ? 1 : days < 365 ? 2 : days < 365 * 3 ? 3 : 4; }

        public void Merge(DiskStats o)
        {
            Bytes += o.Bytes; FileCount += o.FileCount; DirCount += o.DirCount;
            for (int i = 0; i < CatSize.Length; i++) { CatSize[i] += o.CatSize[i]; CatCount[i] += o.CatCount[i]; }
            for (int i = 0; i < 5; i++) { AgeSize[i] += o.AgeSize[i]; AgeCount[i] += o.AgeCount[i]; }
            for (int i = 0; i < 4; i++) Area[i] += o.Area[i];
            Files.AddRange(o.Files);
        }

        public static DiskStats Combine(List<DiskStats> list)
        {
            var c = new DiskStats { Root = string.Join(" + ", list.Select(x => x.Root.TrimEnd('\\')).ToArray()) };
            foreach (var x in list) { c.Merge(x); c.Total += x.Total; c.Free += x.Free; c.When = x.When; }
            c.Files.Sort((a, b) => b.Size.CompareTo(a.Size));
            c.Parts = list;
            return c;
        }

        /// <summary>文件或文件夹被清理、移走之后，把它们从统计里扣掉，不必重新扫描。</summary>
        public void Forget(List<KeyValuePair<string, long>> gone)
        {
            try { Free = new DriveInfo(Root).AvailableFreeSpace; } catch { }
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in gone)
            {
                if (!kv.Key.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) continue;
                set.Add(kv.Key);
                FNode n = Find(kv.Key);
                if (n == null) continue;
                bool dir = n.Parent != null && string.Equals(n.Path, kv.Key, StringComparison.OrdinalIgnoreCase);
                long size = dir ? n.Size : kv.Value, count = dir ? n.Files : 1;
                if (dir) { n.Parent.Kids.Remove(n); n = n.Parent; }
                for (; n != null; n = n.Parent) { n.Size = Math.Max(0, n.Size - size); n.Files = Math.Max(0, n.Files - count); }
            }
            if (set.Count > 0) Files.RemoveAll(delegate(FileStat f)
            {
                bool hit = false;
                for (string p = f.Path; p != null && p.Length > Root.Length && !hit; p = System.IO.Path.GetDirectoryName(p)) hit = set.Contains(p);
                if (!hit) return false;
                CatSize[f.Cat] -= f.Size; CatCount[f.Cat]--; AgeSize[f.Age] -= f.Size; AgeCount[f.Age]--; Area[f.Area] -= f.Size;
                return true;
            });
            // 1 MB 以下的小文件没有逐个记录：用磁盘的真实已用空间校正总数
            Area[AOther] = Math.Max(0, Used - Area[AWin] - Area[AApp] - Area[AUser]);
            CatSize[FileCats.Unread] = Math.Max(0, Used - CatSize.Where((x, k) => k != FileCats.Unread).Sum());
        }

        FNode Find(string path)
        {
            if (Tree == null || !path.StartsWith(Tree.Name, StringComparison.OrdinalIgnoreCase)) return null;
            FNode n = Tree;
            foreach (string part in path.Substring(Tree.Name.Length).Split('\\'))
            {
                FNode k = n.Kids == null ? null : n.Kids.FirstOrDefault(x => string.Equals(x.Name, part, StringComparison.OrdinalIgnoreCase));
                if (k == null) return n;
                n = k;
            }
            return n;
        }
    }

    class ScanResult
    {
        public List<DiskStats> Drives = new List<DiskStats>();
        public List<JunkCategory> Junk = new List<JunkCategory>();
        public double Seconds;
    }

    /// <summary>
    /// 遍历所选磁盘。一次遍历同时得到：空间统计、文件夹树、1 MB 以上的文件、垃圾清单 ——
    /// 概况、清理、空间三页用同一份结果，数字不会互相矛盾。只读。
    /// </summary>
    static class DiskScan
    {
        public const int TreeDepth = 6;
        public const long MinFile = 1L << 20;
        public static int Threads = Math.Max(2, Math.Min(12, System.Environment.ProcessorCount));

        class Job { public string Path; public FNode Node; public int Depth, Ctx, Area; public bool Game; public int Drive; }
        class Local { public DiskStats[] Per; }

        public static ScanResult Run(List<string> roots, Action<string, int> progress, CancellationToken ct)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Action<string, int> rep = progress ?? delegate { };
            var res = new ScanResult();
            string win = Util.Norm(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            string prof = Util.Norm(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var appDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string pd = Util.Norm(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            if (pd != null) appDirs.Add(pd);
            if (prof != null) appDirs.Add(Path.Combine(prof, "AppData"));

            long used = 0;
            foreach (string r in roots)
            {
                var d = new DriveInfo(r);
                var st = new DiskStats { Root = r, Total = d.TotalSize, Free = d.AvailableFreeSpace, Tree = new FNode { Name = r } };
                used += st.Used;
                res.Drives.Add(st);
            }

            rep(L.T("正在检查缓存和临时文件"), 0);
            var junk = new JunkScanner();
            junk.Begin(roots, s => rep(s, 0), ct);

            // ---- 多线程遍历：后进先出，保持深度优先，队列不会无限变长 ----
            var stack = new Stack<Job>();
            for (int i = 0; i < roots.Count; i++) stack.Push(new Job { Path = roots[i], Node = res.Drives[i].Tree, Area = DiskStats.AOther, Drive = i });
            int pending = stack.Count, ticks = 0;
            long seen = 0;
            Exception error = null;
            var locals = new List<Local>();
            var ids = roots.Select(r => FileIds.For(r)).ToList();
            DateTime now = DateTime.Now;

            ThreadStart work = delegate
            {
                var acc = new Local { Per = ids.Select(x => new DiskStats { Ids = x }).ToArray() };
                lock (locals) locals.Add(acc);
                var ents = new List<FastDir.Ent>();
                var push = new List<Job>();
                while (true)
                {
                    Job j;
                    lock (stack)
                    {
                        while (stack.Count == 0 && pending > 0 && error == null) Monitor.Wait(stack);
                        if (pending == 0 || error != null) return;
                        j = stack.Pop();
                    }
                    push.Clear();
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        long b0 = acc.Per[j.Drive].Bytes;
                        if (FastDir.List(j.Path, ents)) Visit(j, ents, acc.Per[j.Drive], push, junk, win, prof, appDirs, now);
                        long s = Interlocked.Add(ref seen, acc.Per[j.Drive].Bytes - b0);
                        if (Interlocked.Increment(ref ticks) % 500 == 0) rep(j.Path, (int)Math.Min(99, 100 * s / Math.Max(1, used)));
                    }
                    catch (Exception ex) { lock (stack) { error = ex; Monitor.PulseAll(stack); } return; }
                    lock (stack)
                    {
                        foreach (var p in push) stack.Push(p);
                        pending += push.Count - 1;
                        if (push.Count > 1 || pending == 0) Monitor.PulseAll(stack); else if (push.Count == 1) Monitor.Pulse(stack);
                    }
                }
            };
            var threads = Enumerable.Range(0, Threads).Select(i => new Thread(work, 1 << 20) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            if (error is OperationCanceledException) throw error;
            if (error != null) throw new Exception(error.Message, error);

            for (int i = 0; i < roots.Count; i++)
            {
                var st = res.Drives[i];
                foreach (var l in locals) st.Merge(l.Per[i]);
                Roll(st.Tree);
                st.Files.Sort((a, b) => b.Size.CompareTo(a.Size));
                long unread = st.Used - st.Bytes;
                if (unread > 0) { st.CatSize[FileCats.Unread] = unread; st.Area[DiskStats.AOther] += unread; }
            }
            res.Junk = junk.End();
            res.Seconds = sw.Elapsed.TotalSeconds;
            return res;
        }

        public static void Sort(FNode n)
        {
            if (n == null || n.Kids == null) return;
            foreach (var k in n.Kids) Sort(k);
            n.Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
        }

        static void Roll(FNode n)
        {
            if (n.Kids == null) return;
            foreach (var k in n.Kids) { Roll(k); n.Size += k.Size; n.Files += k.Files; }
            n.Kids.RemoveAll(k => k.Files == 0);
            n.Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
        }

        static void Visit(Job j, List<FastDir.Ent> ents, DiskStats st, List<Job> push, JunkScanner junk, string win, string prof, HashSet<string> appDirs, DateTime now)
        {
            st.DirCount++;
            string pre = j.Path.TrimEnd('\\') + "\\";
            int ctx = j.Ctx;
            if (ctx >= 0 && j.Depth > 0) foreach (var e in ents) if (e.Name.Length == 4 && string.Equals(e.Name, ".git", StringComparison.OrdinalIgnoreCase)) { ctx = 3; break; }
            bool db = ctx >= 0 && JunkScanner.IsDbDir(ents.Where(e => !e.IsDir).Select(e => e.Name));
            long size = 0, files = 0;
            foreach (var e in ents)
            {
                if (e.IsLink) continue;
                if (e.IsDir)
                {
                    string p = pre + e.Name;
                    var k = new Job { Path = p, Depth = j.Depth + 1, Area = j.Area, Game = j.Game, Drive = j.Drive, Node = j.Node };
                    if (k.Depth <= TreeDepth)
                    {
                        k.Node = new FNode { Parent = j.Node, Name = e.Name, Depth = k.Depth };
                        if (j.Node.Kids == null) j.Node.Kids = new List<FNode>();
                        j.Node.Kids.Add(k.Node);     // 每个目录只由一个线程处理，不需要加锁
                    }
                    k.Ctx = junk.ChildContext(p, e.Name, j.Depth, ctx);
                    if (string.Equals(p, win, StringComparison.OrdinalIgnoreCase) || (j.Depth == 0 && (e.Name.StartsWith("Windows.old", StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("$W") || e.Name == "Recovery"))) k.Area = DiskStats.AWin;
                    else if (k.Ctx == 1 || junk.IsProgram(p) || appDirs.Contains(p)) k.Area = DiskStats.AApp;
                    else if (j.Area == DiskStats.AOther && string.Equals(p, prof, StringComparison.OrdinalIgnoreCase)) k.Area = DiskStats.AUser;
                    if (!k.Game) k.Game = junk.IsGameDir(p);
                    push.Add(k);
                    continue;
                }
                files++;
                if (e.Size > 0 && st.Ids != null && !st.Ids.Add(e.Id)) continue;     // 硬链接：数据已经算过
                size += e.Size;
                string ext = System.IO.Path.GetExtension(e.Name).ToLowerInvariant();
                bool sys = j.Area == DiskStats.AWin || (j.Depth == 0 && (e.Attr & FileAttributes.System) != 0);
                int cat = pre.IndexOf("\\" + Quarantine.FolderName + "\\", StringComparison.OrdinalIgnoreCase) >= 0 ? FileCats.Quar : sys ? FileCats.System : j.Game ? FileCats.Game : FileCats.Of(ext.Length > 1 ? ext.Substring(1) : "");
                int area = sys ? DiskStats.AWin : j.Area == DiskStats.AOther && FileCats.Personal(cat) ? DiskStats.AUser : j.Area;
                int age = DiskStats.AgeOf((now - e.Modified).TotalDays);
                st.CatSize[cat] += e.Size; st.CatCount[cat]++;
                st.AgeSize[age] += e.Size; st.AgeCount[age]++;
                st.Area[area] += e.Size;
                if ((e.Size >= MinFile || (cat == 3 && e.Size > 0 && (ctx == 2 || ctx == 0 && area == DiskStats.AUser && j.Area != DiskStats.AApp))) && pre.IndexOf("\\" + Quarantine.FolderName + "\\", StringComparison.OrdinalIgnoreCase) < 0)     // 隔离区里的只在隔离区页处理；文档不限大小，方便查找
                    st.Files.Add(new FileStat { Path = pre + e.Name, Size = e.Size, Modified = e.Modified, Cat = (byte)cat, Area = (byte)area, Ctx = (sbyte)ctx });
                if (ctx >= 0 && !db) junk.Classify(pre + e.Name, e, ext, ctx);
            }
            st.Bytes += size; st.FileCount += files;
            Interlocked.Add(ref j.Node.Size, size);
            Interlocked.Add(ref j.Node.Files, files);
        }

        /// <summary>点进比 TreeDepth 更深的文件夹时，现场算出它的直接子文件夹。</summary>
        public static void Expand(FNode n, CancellationToken ct)
        {
            if (n.Kids != null || n.Depth < TreeDepth) return;
            var l = new List<FastDir.Ent>();
            string path = n.Path;
            if (!FastDir.List(path, l)) return;
            var kids = l.Where(e => e.IsDir && !e.IsLink).Select(e => new FNode { Parent = n, Name = e.Name, Depth = n.Depth + 1 }).ToList();
            System.Threading.Tasks.Parallel.ForEach(kids, delegate(FNode k) { long f; k.Size = FastDir.Size(path.TrimEnd('\\') + "\\" + k.Name, ct, out f); k.Files = f; });
            ct.ThrowIfCancellationRequested();
            n.Kids = kids.Where(k => k.Files > 0).OrderByDescending(k => k.Size).ToList();
        }
    }

}
