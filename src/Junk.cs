using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GeekCleaner
{
    class JunkItem
    {
        public string FsPath;
        public long Size;
        public bool Checked;
        public string RecycleDrive; // 非 null 表示这是某个盘的回收站
        public string CatName = "";
        public DateTime Used = DateTime.MinValue; // 最后修改/访问时间中较新的一个；MinValue 表示未知
        public int Risk;                          // 0–1 放心清理, 2 先看一眼, 3 由你判断
        public string Why = "";                   // 甄别依据：为什么列出它
        public bool NoQuarantine;                 // 清理时直接删除，不进隔离区

        /// <summary>全软件统一的三档。只有第一档会默认勾选。</summary>
        public static readonly string[] LevelNames = { L.T("放心清理"), L.T("先看一眼"), L.T("由你判断") };
        public int Level { get { return Risk <= 1 ? 0 : Math.Min(3, Risk) - 1; } }
        public int IdleDays { get { return Used == DateTime.MinValue ? -1 : Math.Max(0, (int)(DateTime.Now - Used).TotalDays); } }

        /// <summary>root 为 null 表示任意磁盘。</summary>
        public bool OnDrive(string root) { return root == null || (RecycleDrive ?? FsPath).StartsWith(root, StringComparison.OrdinalIgnoreCase); }

        public static string Ago(int d)
        {
            return d < 60 ? L.F("{0} 天", d) : d < 365 ? L.F("{0} 个月", d / 30) : L.F("{0} 年", d / 365);
        }

        public string IdleText { get { int d = IdleDays; return d < 0 ? "" : d == 0 ? L.T("今天用过") : L.F("{0}没用", Ago(d)); } }
    }

    class JunkCategory
    {
        /// <summary>只含指定磁盘内容的副本（项目对象共用，勾选状态互通）；null 表示全部。</summary>
        public JunkCategory On(HashSet<string> roots)
        {
            var c = (JunkCategory)MemberwiseClone();
            c.Items = roots == null ? Items.ToList() : Items.Where(i => roots.Any(i.OnDrive)).ToList();
            return c;
        }

        public string Name, Hint;
        public bool StopWU, NoQuarantine;
        public int Risk;
        public int Level { get { return Risk <= 1 ? 0 : Math.Min(3, Risk) - 1; } }
        public List<JunkItem> Items = new List<JunkItem>();
        public long Total { get { long t = 0; foreach (var i in Items) t += i.Size; return t; } }
    }

    class JunkResult
    {
        public long Freed, Quarantined;
        public int Deleted;
        public List<string> Failed = new List<string>();
        public HashSet<string> Gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 已经不在原处的路径
    }

    class JunkScanner
    {
        const long GB = 1024L * 1024 * 1024;

        Action<string> progress;
        CancellationToken ct;
        DateTime now;
        int counter;
        readonly HashSet<string> skipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<JunkCategory> cats = new List<JunkCategory>();
        readonly HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);      // 已列在专门分类里的文件，遍历时不再重复列出
        readonly HashSet<string> progSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase), userSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase), gameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        JunkCategory cTmp, cDump, cLog, cBak, cPartial, cBig, cMine, cKeep;

        static readonly HashSet<string> RootSkip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "Program Files", "Program Files (x86)", "$Recycle.Bin", "System Volume Information",
            "Windows.old", "$Windows.~BT", "$Windows.~WS", "Recovery", "Config.Msi", "$WinREAgent", "MSOCache",
            "Documents and Settings", "$SysReset", "$GetCurrent"
        };
        static readonly HashSet<string> AnySkip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".git", "WindowsApps", "WinSxS", "Package Cache", Quarantine.FolderName, "node_modules", ".venv", "venv",
            "site-packages", "$RECYCLE.BIN", "System Volume Information",
            ".claude", ".codex", ".gemini"      // AI 助手的对话记录
        };

        // 甄别上下文：0 普通位置, 1 程序/游戏目录, 2 个人文件夹（文档、桌面、图片…）, 3 代码仓库
        readonly List<string> progDirs = new List<string>(), userDirs = new List<string>();
        static readonly string[] CtxNames = { "", L.T("在程序文件夹里"), L.T("在个人文件夹里"), L.T("在代码项目里") };

        JunkCategory Cat(string name, string hint, int risk)
        {
            var c = cats.FirstOrDefault(x => x.Name == name);
            if (c != null) return c;
            c = new JunkCategory { Name = name, Hint = hint, Risk = risk };
            cats.Add(c);
            return c;
        }

        void Tick(string what)
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref counter) % 300 == 0 && progress != null) progress(L.F("正在扫描: {0}", what));
        }

        void AddItem(JunkCategory c, string path, long size, DateTime used)
        {
            AddItem(c, path, size, used, c.Risk, c.Hint);
        }

        void AddItem(JunkCategory c, string path, long size, DateTime used, int risk, string why)
        {
            var it = new JunkItem { FsPath = path, Size = size, Checked = risk <= 1, Used = used, Risk = Math.Min(3, risk),
                                    CatName = c.Name, Why = why ?? "", NoQuarantine = c.NoQuarantine };
            lock (c) c.Items.Add(it);
        }

        /// <summary>把目录下的每个直接子项作为垃圾项（目录本身保留）。</summary>
        void AddContents(JunkCategory c, string dir, int minAgeHours, string pattern)
        {
            var l = new List<FastDir.Ent>();
            if (string.IsNullOrEmpty(dir) || !FastDir.List(dir, l)) return;
            dir = dir.TrimEnd('\\');
            lock (skipDirs) if (pattern == null) skipDirs.Add(dir);
            string pre = pattern == null ? "" : pattern.Substring(0, pattern.IndexOf('*')), ext = pattern == null ? "" : pattern.Substring(pattern.IndexOf('*') + 1);
            foreach (var e in l)
            {
                Tick(dir);
                if (e.IsLink || !e.Name.StartsWith(pre, StringComparison.OrdinalIgnoreCase) || !e.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) continue;
                if (minAgeHours > 0 && (now - e.Modified).TotalHours < minAgeHours) continue;
                string p = dir + "\\" + e.Name;
                long n;
                DateTime last;
                if (pattern != null && !e.IsDir) lock (taken) if (!taken.Add(p)) continue;
                if (!e.IsDir) AddItem(c, p, e.Size, e.Later);
                else if (pattern == null) { long s = FastDir.Size(p, ct, out n, out last); AddItem(c, p, s, last == DateTime.MinValue ? e.Modified : last); }
                ct.ThrowIfCancellationRequested();
            }
        }

        /// <summary>把整个文件或目录作为一个垃圾项。</summary>
        void AddWhole(JunkCategory c, string path)
        {
            try
            {
                if (File.Exists(path)) { var fi = new FileInfo(path); lock (taken) if (taken.Add(path)) AddItem(c, path, fi.Length, fi.LastWriteTime); }
                else if (Directory.Exists(path))
                {
                    lock (skipDirs) skipDirs.Add(path.TrimEnd('\\'));
                    Tick(path);
                    DateTime last;
                    long n, s = FastDir.Size(path, ct, out n, out last);
                    ct.ThrowIfCancellationRequested();
                    if (s > 0) AddItem(c, path, s, last == DateTime.MinValue ? Directory.GetLastWriteTime(path) : last);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        /// <summary>第一步：已知位置的缓存和临时文件。之后由 DiskScan 边遍历边调用 Classify，最后 End 收尾。</summary>
        /// <summary>回收站里都有什么：“旧电影.mp4 1.8 GB、…”，从大到小列几个。删除的文件名记在 $I 开头的小文件里。</summary>
        static string BinNames(string root)
        {
            var l = new List<KeyValuePair<string, long>>();
            try
            {
                foreach (string f in new[] { root + "$Recycle.Bin" }.Concat(Directory.GetDirectories(root + "$Recycle.Bin")).SelectMany(p => { try { return Directory.GetFiles(p); } catch { return new string[0]; } }))
                {
                    string n = Path.GetFileName(f);
                    if (n.StartsWith("$R") || n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!n.StartsWith("$I")) { l.Add(new KeyValuePair<string, long>(n, new FileInfo(f).Length)); continue; }
                    byte[] b = File.ReadAllBytes(f);
                    if (b.Length < 28) continue;
                    int at = b[0] == 2 ? 28 : 24;
                    string path = System.Text.Encoding.Unicode.GetString(b, at, (b.Length - at) & ~1);
                    int z = path.IndexOf('\0');
                    l.Add(new KeyValuePair<string, long>(Path.GetFileName(z >= 0 ? path.Substring(0, z) : path), BitConverter.ToInt64(b, 8)));
                }
            }
            catch { }
            return l.Count == 0 ? L.T("清空后不能还原") : string.Join(L.T("、"), l.OrderByDescending(x => x.Value).Take(4).Select(x => x.Key + " " + Util.FormatSize(x.Value)).ToArray()) + (l.Count > 4 ? L.T(" 等") : "");
        }

        public void Begin(List<string> driveRoots, Action<string> progress, CancellationToken ct)
        {
            this.progress = progress;
            this.ct = ct;
            now = DateTime.Now;

            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string sysDrive = Path.GetPathRoot(win);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string pdata = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            bool sys = driveRoots.Any(d => string.Equals(d, sysDrive, StringComparison.OrdinalIgnoreCase));

            skipDirs.Add(Util.BackupRoot);
            skipDirs.Add(Path.Combine(pdata, "Microsoft"));

            // 甄别上下文：已安装程序的目录（里面的 .bak、大文件多半是程序自己的数据）、Steam 游戏库、个人文件夹
            foreach (var a in Guard.KnownApps)
                if (a.InstallLocation != null && !a.LocationGuessed && a.InstallLocation.Length > 3) progDirs.Add(a.InstallLocation);
            foreach (string lib in Guard.SteamLibraries()) progDirs.Add(lib);
            foreach (string d in driveRoots)
                foreach (string n in new[] { "Program Files", "Program Files (x86)", "Games", "Epic Games", "WeGameApps", "XboxGames" })
                    progDirs.Add(d + n);
            Environment.SpecialFolder[] uf = {
                Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic
            };
            foreach (var f in uf) { string p = Environment.GetFolderPath(f); if (!string.IsNullOrEmpty(p)) userDirs.Add(p); }
            string od = Environment.GetEnvironmentVariable("OneDrive");
            if (!string.IsNullOrEmpty(od)) userDirs.Add(od);

            foreach (string p in progDirs) progSet.Add(p.TrimEnd('\\'));
            foreach (string p in userDirs) userSet.Add(p.TrimEnd('\\'));
            foreach (string lib in Guard.SteamLibraries()) gameSet.Add(lib.TrimEnd('\\'));
            foreach (string d in driveRoots) foreach (string n in new[] { "Epic Games", "WeGameApps", "XboxGames", "Riot Games", "GOG Games" }) gameSet.Add(d + n);
            foreach (var a in Guard.KnownApps) if (a.Category == "游戏" && a.InstallLocation != null && !a.LocationGuessed) gameSet.Add(a.InstallLocation.TrimEnd('\\'));

            // 类别先按显示顺序建好；同名的归到一起
            cTmp = Cat(L.T("临时文件"), L.T("超过一天没动过的临时文件"), 0);
            cDump = Cat(L.T("崩溃记录"), L.T("程序或系统崩溃时留下，只用于调试"), 0);
            if (sys)
            {
                var c = Cat(L.T("临时文件"), "", 0);
                AddContents(c, Path.GetTempPath(), 24, null);
                if (!string.Equals(Path.GetTempPath().TrimEnd('\\'), Path.Combine(local, "Temp"), StringComparison.OrdinalIgnoreCase)) AddContents(c, Path.Combine(local, "Temp"), 24, null);

                c = Cat(L.T("临时文件"), "", 0);
                AddContents(c, Path.Combine(win, "Temp"), 24, null);

                c = Cat(L.T("Windows 更新缓存"), L.T("已经装好的更新留下的安装包"), 0);
                c.StopWU = true;
                cLog = Cat(L.T("旧日志"), L.T("超过 30 天没有写入的日志"), 1);
                AddContents(c, Path.Combine(win, @"SoftwareDistribution\Download"), 0, null);

                c = Cat(L.T("Windows 更新缓存"), "", 0);
                AddContents(c, Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"), 0, null);
                AddContents(c, Path.Combine(win, @"SoftwareDistribution\DeliveryOptimization"), 0, null);

                c = Cat(L.T("崩溃记录"), "", 0);
                AddContents(c, Path.Combine(local, "CrashDumps"), 0, null);
                AddContents(c, Path.Combine(pdata, @"Microsoft\Windows\WER\ReportArchive"), 0, null);
                AddContents(c, Path.Combine(pdata, @"Microsoft\Windows\WER\ReportQueue"), 0, null);
                AddContents(c, Path.Combine(pdata, @"Microsoft\Windows\WER\Temp"), 0, null);
                AddContents(c, Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), 0, null);
                AddContents(c, Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"), 0, null);
                AddContents(c, Path.Combine(win, "Minidump"), 0, null);
                AddContents(c, Path.Combine(win, "LiveKernelReports"), 0, "*.dmp");
                AddWhole(c, Path.Combine(win, "MEMORY.DMP"));

                c = Cat(L.T("缩略图缓存"), L.T("会自动重新生成"), 0);
                AddContents(c, Path.Combine(local, @"Microsoft\Windows\Explorer"), 0, "thumbcache_*.db");
                AddContents(c, Path.Combine(local, @"Microsoft\Windows\Explorer"), 0, "iconcache_*.db");

                c = Cat(L.T("浏览器缓存"), L.T("只清网页缓存，不动密码、书签和历史记录"), 0);
                string[] chromium = {
                    Path.Combine(local, @"Google\Chrome\User Data"), Path.Combine(local, @"Microsoft\Edge\User Data"),
                    Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), Path.Combine(local, @"360ChromeX\Chrome\User Data"),
                    Path.Combine(local, @"Tencent\QQBrowser\User Data")
                };
                foreach (string ud in chromium)
                {
                    if (!Directory.Exists(ud)) continue;
                    try
                    {
                        foreach (string p in Directory.GetDirectories(ud))
                        {
                            string n = Path.GetFileName(p);
                            if (n != "Default" && !n.StartsWith("Profile ")) continue;
                            AddWhole(c, Path.Combine(p, "Cache"));
                            AddWhole(c, Path.Combine(p, "Code Cache"));
                            AddWhole(c, Path.Combine(p, "GPUCache"));
                            AddWhole(c, Path.Combine(p, @"Service Worker\CacheStorage"));
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
                string ff = Path.Combine(local, @"Mozilla\Firefox\Profiles");
                if (Directory.Exists(ff))
                {
                    try { foreach (string p in Directory.GetDirectories(ff)) AddWhole(c, Path.Combine(p, "cache2")); }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }

                c = Cat(L.T("旧日志"), "", 1);
                AddContents(c, Path.Combine(win, @"Logs\CBS"), 24, null);
                AddContents(c, Path.Combine(win, @"Logs\DISM"), 24, null);
                AddContents(c, Path.Combine(win, @"Logs\WindowsUpdate"), 24, null);

                c = Cat(L.T("开发工具缓存"), L.T("pip、npm、NuGet 的下载缓存，用到时会重新下载"), 2);
                c.NoQuarantine = true;
                AddWhole(c, Path.Combine(local, @"pip\cache"));
                AddWhole(c, Path.Combine(roaming, "npm-cache"));
                AddWhole(c, Path.Combine(local, @"npm-cache"));
                AddWhole(c, Path.Combine(local, @"NuGet\v3-cache"));

                c = Cat(L.T("显卡缓存"), L.T("会自动重新生成，游戏第一次启动可能变慢"), 2);
                c.NoQuarantine = true;
                AddContents(c, Path.Combine(local, "D3DSCache"), 24, null);
                AddContents(c, Path.Combine(local, @"NVIDIA\DXCache"), 24, null);
                AddContents(c, Path.Combine(local, @"NVIDIA\GLCache"), 24, null);
                AddContents(c, Path.Combine(local, @"NVIDIA\OptixCache"), 24, null);
                AddContents(c, Path.Combine(local, @"AMD\DxCache"), 24, null);
                AddContents(c, Path.Combine(local, @"AMD\DxcCache"), 24, null);
                AddContents(c, Path.Combine(local, @"AMD\GLCache"), 24, null);
                AddContents(c, Path.Combine(local, @"AMD\VkCache"), 24, null);

                c = Cat(L.T("旧安装包"), L.T("“下载”里超过 60 天的安装包"), 2);
                string dl = Path.Combine(prof, "Downloads");
                AddContents(c, dl, 24 * 60, "*.exe");
                AddContents(c, dl, 24 * 60, "*.msi");
                AddContents(c, dl, 24 * 60, "*.iso");
                string sorted = Path.Combine(dl, L.T("安装包"));     // 「整理文件」归好类的安装包
                foreach (string p in new[] { "*.exe", "*.msi", "*.iso" }) AddContents(c, sorted, 24 * 60, p);

                c = Cat(L.T("旧的 Windows"), L.T("电脑正常就可以删，删后不能退回旧版本"), 2);
                c.NoQuarantine = true;
                AddWhole(c, sysDrive + "Windows.old");
                AddWhole(c, sysDrive + "$Windows.~BT");
                AddWhole(c, sysDrive + "$Windows.~WS");
            }

            // 回收站
            var rb = Cat(L.T("回收站"), L.T("你删除过的文件，清空后不能还原"), 2);
            rb.NoQuarantine = true;
            foreach (string d in driveRoots)
            {
                try
                {
                    var info = new Native.SHQUERYRBINFO();
                    info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.SHQUERYRBINFO));
                    if (Native.SHQueryRecycleBin(d, ref info) == 0 && info.i64NumItems > 0)
                        rb.Items.Add(new JunkItem { FsPath = L.F("回收站 {0}（{1} 个文件）", d.TrimEnd('\\'), info.i64NumItems), Size = info.i64Size, Checked = false, Risk = 2, NoQuarantine = true, RecycleDrive = d, CatName = rb.Name, Why = BinNames(d) });
                }
                catch { }
            }

            // 遍历磁盘时逐个甄别的类别
            cLog = Cat(L.T("旧日志"), L.T("超过 30 天没有写入的日志"), 1);
            cPartial = Cat(L.T("没下完的文件"), L.T("超过 7 天没有继续的下载"), 2);
            cBak = Cat(L.T("备份文件"), L.T("超过 30 天的 .bak 和 .old"), 2);
            cMine = Cat(L.T("散落的临时文件"), L.T("不在程序目录里的临时文件和旧日志，可能是你自己留的"), 2);
            cKeep = Cat(L.T("可能有用的备份"), L.T("在个人文件夹、程序或代码项目里，可能是特意留的"), 3);
            cBig = Cat(L.T("大文件"), L.T("1 GB 以上，不一定是垃圾"), 3);
        }

        /// <summary>收尾：各类按大小排好，去掉空类别，按“放心 → 先看 → 由你判断”排列。</summary>
        public List<JunkCategory> End()
        {
            foreach (var c in cats) c.Items.Sort((a, b) => b.Size.CompareTo(a.Size));
            return cats.Where(c => c.Items.Count > 0).OrderBy(c => c.Level).ThenByDescending(c => c.Total).ToList();
        }

        /// <summary>子文件夹的甄别上下文；-1 表示里面的文件都不参与甄别。遍历自上而下，所以只需比较文件夹本身。</summary>
        public int ChildContext(string path, string name, int parentDepth, int ctx)
        {
            if (ctx < 0 || (parentDepth == 0 && RootSkip.Contains(name)) || AnySkip.Contains(name) || skipDirs.Contains(path)) return -1;
            if (ctx != 0) return ctx;
            return progSet.Contains(path) ? 1 : userSet.Contains(path) ? 2 : 0;
        }

        public bool IsProgram(string path) { return progSet.Contains(path); }
        public bool IsGameDir(string path) { return gameSet.Contains(path); }

        public static readonly HashSet<string> VDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".vhd", ".vhdx", ".vmdk", ".vdi", ".qcow2", ".avhdx", ".vmem", ".vmsn"
        };

        /// <summary>
        /// 程序自己存数据的地方：程序和游戏目录、AppData、ProgramData、Windows；临时文件还包括名叫 Temp / Tmp 的文件夹。
        /// 其他位置的日志和临时文件可能是用户自己的项目记录，不能默认勾选，更不能直接永久删除。
        /// </summary>
        public static bool ProgramData(string path, int ctx, bool temp)
        {
            if (ctx == 2 || path.IndexOf("\\DwnlData\\", StringComparison.OrdinalIgnoreCase) > 0) return false;     // DwnlData：IDM 的续传记录
            if (ctx == 1) return true;
            foreach (string s in new[] { "\\AppData\\", "\\ProgramData\\", "\\Windows\\" }) if (path.IndexOf(s, StringComparison.OrdinalIgnoreCase) > 0) return true;
            return temp && (path.IndexOf("\\Temp\\", StringComparison.OrdinalIgnoreCase) > 0 || path.IndexOf("\\Tmp\\", StringComparison.OrdinalIgnoreCase) > 0);
        }

        static readonly HashSet<string> DbExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".ldb", ".sst", ".edb", ".jrs", ".jcp", ".chk", ".ldf", ".ibd" };

        /// <summary>
        /// 数据库文件夹（LevelDB / RocksDB、Windows 的 ESE、SQL 数据库等）。里面的 000020.log、V01.log 是数据本身，
        /// 不是日志，删掉会丢失网页数据、登录状态或聊天记录，所以整个文件夹都不列入垃圾。
        /// </summary>
        public static bool IsDbDir(IEnumerable<string> names)
        {
            foreach (string n in names)
                if (n.Equals("CURRENT", StringComparison.OrdinalIgnoreCase) || n.StartsWith("MANIFEST-", StringComparison.OrdinalIgnoreCase) || DbExt.Contains(Path.GetExtension(n))) return true;
            return false;
        }

        /// <summary>日志是文字。开头含有空字节（UTF-16 除外）的是数据文件；读不了的也当作不是日志。</summary>
        public static bool LooksText(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[1024];
                    int n = fs.Read(b, 0, b.Length);
                    if (n >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF))) return true;
                    return n > 0 && Array.IndexOf(b, (byte)0, 0, n) < 0;
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// 按扩展名 + 所在位置 + 闲置时间甄别。同一种文件放在不同位置，重要程度不同：
        /// 代码项目里的 .log / .tmp 可能是项目文件，程序目录里的 .bak 多半是程序自己的配置备份，
        /// 程序和游戏目录里的大文件是程序数据 —— 这些要么不列出，要么降为「自行判断」。
        /// </summary>
        public void Classify(string path, FastDir.Ent f, string ext, int ctx)
        {
            string name = f.Name;
            bool thumbs = string.Equals(name, "Thumbs.db", StringComparison.OrdinalIgnoreCase), office = name.StartsWith("~$");
            if ((f.Attr & FileAttributes.System) != 0 && !thumbs) return;
            bool tmp = thumbs || office || ext == ".tmp" || ext == ".temp", bak = ext == ".bak" || ext == ".old";
            if (!tmp && !bak && f.Size < GB && ext != ".dmp" && ext != ".mdmp" && ext != ".hdmp" && ext != ".crdownload" && ext != ".part" && ext != ".partial" && ext != ".log") return;
            if (taken.Contains(path)) return;
            double ageH = (now - f.Modified).TotalHours;
            string where = CtxNames[ctx];

            if (tmp)
            {
                if (ctx == 3 || ageH < (ctx == 1 ? 24 * 7 : 24)) return;
                string why = thumbs ? L.T("缩略图缓存") : office ? L.T("Office 留下的锁定文件") : L.T("临时文件");
                if (!thumbs && !ProgramData(path, ctx, true)) AddItem(cMine, path, f.Size, f.Later, 2, why); else AddItem(cTmp, path, f.Size, f.Later, 1, why);
            }
            else if (ext == ".dmp" || ext == ".mdmp" || ext == ".hdmp")
            {
                if (ctx != 3 && ageH >= 24) AddItem(cDump, path, f.Size, f.Later, 0, L.T("崩溃时的内存记录"));
            }
            else if (ext == ".crdownload" || ext == ".part" || ext == ".partial")
            {
                if (ageH >= 24 * 7) AddItem(cPartial, path, f.Size, f.Later, 2, L.T("没有下载完"));
            }
            else if (ext == ".log")
            {
                if (ctx == 3 || ageH < 24 * 30 || f.Size == 0 || !LooksText(path)) return;
                if (!ProgramData(path, ctx, false)) AddItem(cMine, path, f.Size, f.Modified, 2, L.T("旧日志")); else AddItem(cLog, path, f.Size, f.Modified, 1, L.T("旧日志"));
            }
            else if (bak)
            {
                if (ageH < 24 * 30) return;
                if (!ProgramData(path, ctx, true)) AddItem(cKeep, path, f.Size, f.Modified, 3, where.Length > 0 ? where : L.T("可能是你自己做的备份")); else if (ctx != 0) AddItem(cKeep, path, f.Size, f.Modified, 3, where); else AddItem(cBak, path, f.Size, f.Modified, 2, L.T("旧备份"));
            }
            else if (ctx != 1 && (ctx != 3 || VDisk.Contains(ext)))     // 代码项目里的大文件是项目的一部分，和空间页一样不处理
                AddItem(cBig, path, f.Size, f.Later, 3, VDisk.Contains(ext) ? L.T("虚拟机磁盘，删除会丢失里面的全部内容") : where.Length > 0 ? where : L.T("大文件"));
        }

        // ================= 清理 =================

        public static JunkResult Clean(List<JunkCategory> cats, Action<string> progress, CancellationToken ct)
        {
            var r = new JunkResult();
            bool wu = cats.Any(c => c.StopWU && c.Items.Any(i => i.Checked));
            if (wu)
            {
                if (progress != null) progress(L.T("正在暂停 Windows 更新服务…"));
                Util.RunWait("net.exe", "stop wuauserv /y", true);
            }
            Quarantine.Session q = null;
            try
            {
                int n = 0;
                foreach (var c in cats)
                {
                    var keep = new List<JunkItem>();
                    foreach (var it in c.Items)
                    {
                        if (!it.Checked || ct.IsCancellationRequested) { keep.Add(it); continue; }
                        if (++n % 20 == 0 && progress != null) progress(L.F("正在清理: {0}", it.FsPath));
                        if (it.RecycleDrive != null)
                        {
                            int hr = Native.SHEmptyRecycleBin(IntPtr.Zero, it.RecycleDrive, 7);
                            if (hr == 0) { r.Freed += it.Size; r.Deleted++; r.Gone.Add(it.FsPath); }
                            else { r.Failed.Add(it.FsPath); keep.Add(it); }
                            continue;
                        }
                        if (it.Risk >= 2 && !it.NoQuarantine)
                        {
                            // 需要确认的项目（备份、旧安装包、大文件…）先移入隔离区，可恢复
                            if (q == null) q = Quarantine.Begin(L.T("清理的垃圾"));
                            if (q.Move(it.FsPath, it.Size)) { r.Quarantined += it.Size; r.Deleted++; r.Gone.Add(it.FsPath); }
                            else { r.Failed.Add(it.FsPath); keep.Add(it); } // 移不进隔离区就不删：绝不改成永久删除
                            continue;
                        }
                        int before = r.Failed.Count;
                        r.Freed += Util.DeleteTree(it.FsPath, r.Failed, false);
                        if (r.Failed.Count == before) { r.Deleted++; r.Gone.Add(it.FsPath); }
                        else if (File.Exists(it.FsPath) || Directory.Exists(it.FsPath)) keep.Add(it);
                    }
                    c.Items = keep;
                }
            }
            finally
            {
                if (wu) Util.RunWait("net.exe", "start wuauserv", true);
                if (q != null) q.Finish(null);
            }
            return r;
        }
    }
}
