using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace GeekCleaner
{
    enum LeftKind { RegKey, RegValue, File, Dir, Service, Task, Hosts, LinkArgs, Proxy, Cert, Wmi }

    class LeftoverItem
    {
        public LeftKind Kind;
        public string Hive, KeyPath, ValueName, FsPath, Detail = "";
        public bool Checked = true;
        public string Owner; // 批量卸载时，标明属于哪个程序
        public long Size = -1;   // 文件/文件夹的大小
        public string Warn = ""; // 需要特别注意的原因（这类项默认不勾选）
        public AppEntry App;     // 属于哪个程序（用于删除前再次安全检查）
        public bool SysFile;     // Windows 目录里的单个文件（没有签名、有充分证据属于它）
        public byte[] Raw;       // hosts 的原始行 / 证书内容

        public string HiveFull { get { return Hive == "HKLM" ? "HKEY_LOCAL_MACHINE" : Hive == "HKU" ? "HKEY_USERS" : "HKEY_CURRENT_USER"; } }

        /// <summary>界面分组：0 程序文件，1 自启动，2 系统改动，3 注册信息。</summary>
        public int Group
        {
            get
            {
                if (Kind == LeftKind.Dir || Kind == LeftKind.File) return 0;
                if (Kind == LeftKind.Service || Kind == LeftKind.Task || Kind == LeftKind.Wmi) return 1;
                if (Kind == LeftKind.Hosts || Kind == LeftKind.LinkArgs || Kind == LeftKind.Proxy || Kind == LeftKind.Cert) return 2;
                string k = KeyPath ?? "";
                if (Regex.IsMatch(k, @"\\(Run|RunOnce|Winlogon|SilentProcessExit|Image File Execution Options)(\\|$)", RegexOptions.IgnoreCase)) return 1;
                if (Regex.IsMatch(k, @"\\(Policies|FirewallRules|Internet Explorer)(\\|$)", RegexOptions.IgnoreCase)) return 2;
                return 3;
            }
        }

        public static readonly string[] GroupNames = { L.T("程序文件"), L.T("自动启动"), L.T("系统改动"), L.T("注册信息") };

        public string Display
        {
            get
            {
                switch (Kind)
                {
                    case LeftKind.RegKey: return HiveFull + "\\" + KeyPath;
                    case LeftKind.RegValue: return HiveFull + "\\" + KeyPath + "  →  [" + (ValueName == "" ? L.T("(默认)") : ValueName) + "]";
                    case LeftKind.Service: return L.F("服务: {0}", FsPath);
                    case LeftKind.Task: return L.F("计划任务: {0}", FsPath);
                    case LeftKind.Hosts: return "hosts: " + ValueName;
                    case LeftKind.LinkArgs: return L.F("快捷方式网址: {0}", FsPath);
                    case LeftKind.Proxy: return L.F("系统代理: {0}", ValueName);
                    case LeftKind.Cert: return L.F("根证书: {0}", ValueName);
                    case LeftKind.Wmi: return L.F("WMI 自启动: {0}", ValueName);
                    default: return FsPath;
                }
            }
        }

        public string TypeText
        {
            get
            {
                switch (Kind)
                {
                    case LeftKind.RegKey: return L.T("注册表项");
                    case LeftKind.RegValue: return L.T("注册表值");
                    case LeftKind.Service: return L.T("系统服务");
                    case LeftKind.Task: return L.T("计划任务");
                    case LeftKind.Dir: return L.T("文件夹");
                    case LeftKind.Hosts: return L.T("hosts 记录");
                    case LeftKind.LinkArgs: return L.T("快捷方式");
                    case LeftKind.Proxy: return L.T("系统代理");
                    case LeftKind.Cert: return L.T("根证书");
                    case LeftKind.Wmi: return "WMI";
                    default: return L.T("文件");
                }
            }
        }
    }

    /// <summary>扫描一个程序在注册表、磁盘、服务、计划任务中的全部关联项。</summary>
    class LeftoverScanner
    {
        static readonly HashSet<string> Blacklist = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "microsoft", "microsoft corporation", "windows", "system", "system32", "common", "program", "programs",
            "software", "update", "updater", "setup", "install", "installer", "uninstall", "driver", "drivers",
            "classes", "policies", "wow6432node", "clients", "user", "users", "data", "temp", "cache", "default",
            "app", "apps", "application", "applications", "tools", "tool", "game", "games", "player", "media",
            "office", "server", "client", "service", "services", "runtime", "desktop", "launcher", "python", "java",
            "bin", "x64", "x86", "current", "release", "main", "core", "help", "config", "settings", "local",
            "roaming", "shell", "explorer", "internet", "network", "security", "google", "intel", "nvidia", "amd",
            "adobe", "apple", "mozilla", "registeredapplications", "odbc", "khronos", "node", "net", ".net", "sdk",
            "web", "browser", "video", "audio", "music", "driver", "fonts", "packages", "plugins", "resources"
        };

        static readonly HashSet<string> SkipKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\SideBySide",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModel",
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Perflib",
            @"SOFTWARE\WOW6432Node\Classes",   // 与 Classes\WOW6432Node 是同一份内容，只看一处
            @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel",
            @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppContainer"
        };

        const int MaxItems = 5000;

        readonly AppEntry app;
        readonly string inst;           // 可用于路径匹配的安装目录（已校验安全），否则为 null
        public readonly Tracer Trace;   // 顺藤摸瓜的结果：只有主目录可信时才按路径匹配注册表值、服务、任务、快捷方式
        bool instSure { get { return Trace.MainSure; } }
        bool prepared;
        public string Timing = "";      // 各阶段用时，自测时查看
        System.Diagnostics.Stopwatch watch;
        readonly HashSet<string> guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 它注册的组件编号
        readonly HashSet<string> progIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 它注册的文件类型
        public readonly List<string> Blocked = new List<string>(); // 被安全检查排除的位置
        readonly string publisher;
        readonly HashSet<string> terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        List<LeftoverItem> items;
        HashSet<string> addedKeys;
        List<string> addedDirs;
        Action<string> progress;
        CancellationToken ct;
        int counter;

        public LeftoverScanner(AppEntry a)
        {
            app = a;
            if (a.InstallLocation != null && a.InstallLocation.Length >= 8 && Util.IsSafePath(a.InstallLocation) &&
                Guard.CheckWholeDirQuiet(a.InstallLocation))
                inst = a.InstallLocation;

            string clean = CleanName(a.Name);
            AddTerm(clean);
            AddTerm(clean.Replace(" ", ""));
            if (inst != null && !a.LocationGuessed) AddTerm(Path.GetFileName(inst));
            if (a.KeyName != null && a.Kind != AppKind.Store)
            {
                AddTerm(a.KeyName);
                if (a.KeyName.EndsWith("_is1", StringComparison.OrdinalIgnoreCase))
                    AddTerm(a.KeyName.Substring(0, a.KeyName.Length - 4));
            }
            string pub = (a.Publisher ?? "").Trim();
            if (pub.Length >= 3 && !Blacklist.Contains(pub) && !terms.Contains(pub)) publisher = pub;
            Trace = new Tracer(a, inst, terms);
        }

        /// <summary>收集证据。要在运行程序自带的卸载程序之前调用。</summary>
        public void Prepare(Action<string> progress, CancellationToken ct)
        {
            if (prepared) return;
            Trace.Build(progress, ct);
            NoteStartup();
            prepared = true;
        }

        const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        readonly List<string> startNames = new List<string>();     // 主键|Run 或 Run32|名称

        /// <summary>记下它的开机启动项名称：启动项删掉以后，Windows 还留着同名的开关记录，要一起清掉。</summary>
        void NoteStartup()
        {
            if (!instSure) return;
            foreach (string hive in new[] { "HKCU", "HKLM" })
                foreach (string sub in new[] { "Run", "Run32" })
                    try
                    {
                        using (var bk = OpenHive(hive))
                        using (var k = bk.OpenSubKey((sub == "Run" ? "SOFTWARE\\" : "SOFTWARE\\WOW6432Node\\") + @"Microsoft\Windows\CurrentVersion\Run"))
                            if (k != null)
                                foreach (string n in k.GetValueNames())
                                    if (Trace.Mentions(Convert.ToString(k.GetValue(n))) != null) startNames.Add(hive + "|" + sub + "|" + n);
                    }
                    catch { }
        }

        public IEnumerable<string> Terms { get { return terms; } }

        public static string CleanName(string name)
        {
            string s = Regex.Replace(name ?? "", @"\s*[\(\[（][^\)\]）]*[\)\]）]", "");
            for (int i = 0; i < 3; i++)
            {
                s = Regex.Replace(s, @"\s+(x64|x86|64-bit|32-bit|64位|32位)\s*$", "", RegexOptions.IgnoreCase);
                s = Regex.Replace(s, @"[\s\-_]*\b(version\s*|ver\.?\s*|v)?\d+([\.\-_]\d+)*\s*$", "", RegexOptions.IgnoreCase);
            }
            return s.Trim();
        }

        /// <summary>到处都有的通用名称（bin、app、update…），不能作为归属依据。</summary>
        public static bool IsGeneric(string name) { return Blacklist.Contains(name) || name.Length < 3; }

        void AddTerm(string s)
        {
            if (s == null) return;
            s = s.Trim();
            bool cjk = s.Any(c => c >= 0x2E80);
            if (s.Length < (cjk ? 2 : 3)) return;
            if (Blacklist.Contains(s)) return;
            if (s.All(c => char.IsDigit(c) || c == '.' || c == ' ')) return;
            terms.Add(s);
        }

        bool NameMatches(string keyName)
        {
            if (terms.Contains(keyName)) return true;
            if (keyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && keyName.Length > 4)
                return terms.Contains(keyName.Substring(0, keyName.Length - 4));
            return false;
        }

        void Add(LeftoverItem it)
        {
            lock (items) if (items.Count < MaxItems) items.Add(it);
        }

        void Tick(string what)
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref counter) % 400 == 0 && progress != null) progress(L.F("正在扫描残留: {0}", what));
        }

        public List<LeftoverItem> Scan(Action<string> progress, CancellationToken ct)
        {
            this.progress = progress;
            this.ct = ct;
            items = new List<LeftoverItem>();
            addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            addedDirs = new List<string>();
            Blocked.Clear();
            Prepare(progress, ct);

            Timing = "";
            watch = System.Diagnostics.Stopwatch.StartNew();
            // 1. 程序自身的卸载注册表项
            if (app.RegHive != null && app.RegPath != null)
            {
                using (var bk = OpenHive(app.RegHive))
                using (var k = bk.OpenSubKey(app.RegPath))
                    if (k != null) AddKey(app.RegHive, app.RegPath, L.T("卸载信息"));
            }

            // 2. 全面遍历注册表 HKCU\Software 与 HKLM\SOFTWARE（含 WOW6432Node、Classes）
            try
            {
                var roots = new List<string[]> { new[] { "HKCU", "SOFTWARE" }, new[] { "HKLM", "SOFTWARE" } };
                foreach (string sid in OtherUsers()) roots.Add(new[] { "HKU", sid + "\\SOFTWARE" });
                Parallel.ForEach(roots, delegate(string[] r)
                {
                    using (var bk = OpenHive(r[0]))
                    using (var k = bk.OpenSubKey(r[1]))
                        if (k != null) Walk(k, r[0], r[1], 0);
                });
            }
            catch (AggregateException ae)
            {
                if (ae.Flatten().InnerExceptions.Any(x => x is OperationCanceledException)) throw new OperationCanceledException();
                throw;
            }

            Lap(L.T("注册表"));
            ScanServices();
            ScanFirewall();
            ScanTasks();
            Lap(L.T("服务和任务"));
            ScanComponents();
            Lap(L.T("组件"));
            ScanChanges();
            NoteStartup();
            foreach (string s in startNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string[] p = s.Split('|');
                using (var bk = OpenHive(p[0]))
                using (var k = bk.OpenSubKey(Approved + p[1]))
                    if (k != null && k.GetValue(p[2]) != null)
                        Add(new LeftoverItem { Kind = LeftKind.RegValue, Hive = p[0], KeyPath = Approved + p[1], ValueName = p[2], Detail = L.T("开机启动的开关记录") });
            }
            Lap(L.T("系统改动"));
            ScanFiles();
            Lap(L.T("文件"));
            return Tidy();
        }

        void Lap(string name) { Timing += name + " " + watch.Elapsed.TotalSeconds.ToString("0.0") + "s  "; watch.Restart(); }

        public static RegistryKey OpenHive(string hive)
        {
            return RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : hive == "HKU" ? RegistryHive.Users : RegistryHive.CurrentUser, RegistryView.Registry64);
        }

        void AddKey(string hive, string path, string detail)
        {
            lock (addedKeys) if (!addedKeys.Add(hive + "\\" + path)) return;
            Add(new LeftoverItem { Kind = LeftKind.RegKey, Hive = hive, KeyPath = path, Detail = detail });
        }

        void Walk(RegistryKey key, string hive, string path, int depth)
        {
            Tick(hive + "\\" + path);
            string[] subs;
            try { subs = key.GetSubKeyNames(); } catch { return; }

            // 值：数据或名称中引用了安装目录
            if (instSure)
            {
                bool usage = path.IndexOf(@"\UserAssist\", StringComparison.OrdinalIgnoreCase) >= 0;
                var hits = new List<string[]>();
                try { Sys.EachPathValue(key, usage, delegate(string n, string v)
                {
                    if (Trace.Mentions(n) != null || (usage && Trace.Mentions(UsagePath(n)) != null)) hits.Add(new[] { n, usage ? L.T("使用记录") : n });
                    else if (v != null && Trace.Mentions(v) != null) hits.Add(new[] { n, v.Replace('\0', ' ').Trim() });
                }); } catch { }
                {
                    foreach (var h in hits)
                    {
                        string n = h[0];
                        try
                        {
                            string shown = h[1];
                            if (shown != null)
                            {
                                // 组件注册（CLSID / TypeLib / AppID）：整个编号项一起删，不留空壳
                                Match com = ComRx.Match(path);
                                if (com.Success)
                                {
                                    lock (guids) guids.Add(com.Groups[2].Value);
                                    AddKey(hive, com.Groups[1].Value, L.F("组件注册: {0}", shown));
                                    shown = null;
                                }
                            }
                            if (shown != null && n == "" && path.EndsWith("\\command", StringComparison.OrdinalIgnoreCase))
                            {
                                // ...\shell\<动作>\command 指向本程序：整个右键菜单/打开方式动作项一并删除
                                string verb = path.Substring(0, path.Length - 8);
                                int cut = verb.LastIndexOf('\\');
                                if (cut > 0 && verb.Substring(0, cut).EndsWith("\\shell", StringComparison.OrdinalIgnoreCase))
                                {
                                    string cls = OwnClass(hive, verb);
                                    if (cls != null) lock (progIds) progIds.Add(cls.Substring(cls.LastIndexOf('\\') + 1));
                                    AddKey(hive, cls ?? verb, (cls != null ? L.T("它注册的文件类型: ") : L.T("右键菜单: ")) + (shown.Length > 120 ? shown.Substring(0, 120) + "…" : shown));
                                    shown = null;
                                }
                            }
                            if (shown != null)
                            {
                                if (shown.Length > 160) shown = shown.Substring(0, 160) + "…";
                                Add(new LeftoverItem { Kind = LeftKind.RegValue, Hive = hive, KeyPath = path, ValueName = n, Detail = L.F("指向它的文件: {0}", shown) });
                            }
                        }
                        catch { }
                    }
                }
            }

            // 顶层两级和子项很多的分支并行遍历（Classes\CLSID 等一个分支就有上万项）
            if (depth <= 1 || subs.Length > 300) Parallel.ForEach(subs, delegate(string sub) { Visit(key, hive, path, depth, sub); });
            else foreach (string sub in subs) Visit(key, hive, path, depth, sub);
        }

        void Visit(RegistryKey key, string hive, string path, int depth, string sub)
        {
            string subPath = path + "\\" + sub;
            if (SkipKeys.Contains(subPath)) return;
            lock (addedKeys) if (addedKeys.Contains(hive + "\\" + subPath)) return;
            int d = depth + 1;

            if (d <= 4 && NameMatches(sub))
            {
                AddKey(hive, subPath, L.T("名称与程序匹配"));
                return;
            }
            if (d <= 2 && publisher != null && string.Equals(sub, publisher, StringComparison.OrdinalIgnoreCase))
            {
                // 发布者项：只有当其下全部子项都属于本程序时才整体删除
                try
                {
                    using (var pk = key.OpenSubKey(sub))
                    {
                        if (pk != null)
                        {
                            string[] ps = pk.GetSubKeyNames();
                            if (ps.Length > 0 && ps.All(NameMatches))
                            {
                                AddKey(hive, subPath, L.T("发布者项（仅包含本程序）"));
                                return;
                            }
                        }
                    }
                }
                catch { }
            }
            if (inst == null && d >= 4) return; // 没有安装目录可匹配时无需深入

            RegistryKey sk = null;
            try { sk = key.OpenSubKey(sub); } catch { }
            if (sk == null) return;
            try { Walk(sk, hive, subPath, d); }
            finally { sk.Dispose(); }
        }

        void ScanServices()
        {
            const string root = @"SYSTEM\CurrentControlSet\Services";
            try
            {
                using (var bk = OpenHive("HKLM"))
                using (var k = bk.OpenSubKey(root))
                {
                    if (k == null) return;
                    foreach (string sub in k.GetSubKeyNames())
                    {
                        Tick(L.F("服务 {0}", sub));
                        try
                        {
                            using (var s = k.OpenSubKey(sub))
                            {
                                if (s == null) continue;
                                string cmd = Sys.ServiceCommand(s);
                                if (!instSure || cmd.Length == 0) continue;
                                string hit = Trace.Mentions(cmd) ?? Sys.FilesIn(cmd).FirstOrDefault(Trace.Has);
                                if (hit == null) continue;
                                object type = s.GetValue("Type");
                                bool drv = type is int && ((int)type & 3) != 0;
                                Add(new LeftoverItem { Kind = LeftKind.Service, FsPath = sub, Detail = (drv ? L.T("驱动，运行 ") : L.T("服务，运行 ")) + hit });
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        void ScanFirewall()
        {
            if (!instSure) return;
            const string path = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
            try
            {
                using (var bk = OpenHive("HKLM"))
                using (var k = bk.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string n in k.GetValueNames())
                    {
                        string s = k.GetValue(n) as string;
                        if (s != null && Trace.Mentions(s) != null)
                            Add(new LeftoverItem { Kind = LeftKind.RegValue, Hive = "HKLM", KeyPath = path, ValueName = n, Detail = L.T("防火墙规则") });
                    }
                }
            }
            catch { }
        }

        void ScanTasks()
        {
            if (!instSure) return;
            string root = Sys.TaskRoot;
            foreach (string f in Sys.TaskFiles())
            {
                Tick(L.T("计划任务"));
                try
                {
                    if (new FileInfo(f).Length >= 1024 * 1024) continue;
                    string hit = Trace.Mentions(File.ReadAllText(f).Replace("&amp;", "&"));
                    if (hit != null) Add(new LeftoverItem { Kind = LeftKind.Task, FsPath = f.Substring(root.Length), Detail = L.F("定时运行 {0}", hit) });
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }

        void AddPath(string p, string detail) { AddPath(p, detail, ""); }

        void AddPath(string p, string detail, string warn)
        {
            p = Util.Norm(p);
            if (p == null) return;
            if (Util.IsUnder(p, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
            {
                // Windows 目录里只接受追查到的单个文件，且必须没有签名
                if (File.Exists(p) && !Sys.IsSigned(p))
                    Add(new LeftoverItem { Kind = LeftKind.File, FsPath = p, Detail = detail, App = app, SysFile = true, Size = new FileInfo(p).Length, Warn = warn, Checked = warn.Length == 0 });
                return;
            }
            if (!Util.IsSafePath(p)) { lock (Blocked) Blocked.Add(L.F("{0}  （系统或平台目录）", p)); return; }
            foreach (string d in addedDirs)
                if (Util.IsUnder(p, d)) return;
            bool isDir = Directory.Exists(p);
            if (!isDir && !File.Exists(p)) return;
            var it = new LeftoverItem { Kind = isDir ? LeftKind.Dir : LeftKind.File, FsPath = p, Detail = detail, App = app };
            if (isDir)
            {
                string why;
                int v = Guard.CheckWholeDir(p, app, out why);
                if (v == 2) { lock (Blocked) Blocked.Add(L.F("{0}  （{1}）", p, why)); return; }
                addedDirs.Add(p);
                it.Size = Util.DirSize(p, ct);
                bool isInst = inst != null && string.Equals(p, inst, StringComparison.OrdinalIgnoreCase);
                if (isInst && !instSure) it.Warn = L.T("安装目录是推断的，请打开确认确实是这个程序的文件夹");
                else if (!isInst && it.Size >= 20L << 30) it.Warn = L.F("文件夹很大（{0}），请确认里面没有你的其他数据", Util.FormatSize(it.Size));
                else if (!isInst && it.Size >= 2L << 30 && !Guard.NameLike(p, app)) it.Warn = L.T("文件夹名与程序名不太相符，且超过 2 GB");
                else if (!isInst && !Trace.Has(p) && HasPersonalData(p)) it.Warn = L.T("里面可能有你的数据（笔记、存档、文档）");
            }
            else
            {
                try { it.Size = new FileInfo(p).Length; } catch { }
            }
            if (warn.Length > 0) it.Warn = warn;
            if (it.Warn.Length > 0) it.Checked = false;
            Add(it);
        }

        void ScanDirRoot(string root, string label)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); } catch { return; }
            foreach (string dir in dirs)
            {
                Tick(dir);
                string name = Path.GetFileName(dir);
                if (terms.Contains(name)) { AddPath(dir, label); continue; }
                if (publisher != null && string.Equals(name, publisher, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string[] subs = Directory.GetDirectories(dir);
                        string[] files = Directory.GetFiles(dir);
                        var matched = subs.Where(s => terms.Contains(Path.GetFileName(s))).ToList();
                        if (files.Length == 0 && subs.Length > 0 && matched.Count == subs.Length) AddPath(dir, L.F("{0}（发布者文件夹，仅含本程序）", label));
                        else foreach (string m in matched) AddPath(m, label);
                    }
                    catch { }
                }
            }
        }

        void ScanFiles()
        {
            if (inst != null && Directory.Exists(inst))
                AddPath(inst, instSure ? L.T("安装目录") : L.T("安装目录（推断得出，请确认）"));
            if (app.Launcher == "Steam" && app.Manifest != null && Regex.IsMatch(Path.GetFileName(app.Manifest), @"^appmanifest_\d+\.acf$")) AddPath(app.Manifest, L.T("Steam 的安装记录"));
            foreach (string o in Trace.Owned)
            {
                string w;
                if (Trace.Why.TryGetValue(o, out w)) AddPath(o, L.F("隐藏组件：{0}", w));
            }
            foreach (var kv in Trace.Weak) AddPath(kv.Key, L.F("可能有关：{0}", kv.Value), L.F("证据不足，请确认：{0}", kv.Value));

            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            ScanDirRoot(roaming, L.T("用户数据 (AppData\\Roaming)"));
            ScanDirRoot(local, L.T("用户数据 (AppData\\Local)"));
            ScanDirRoot(Path.Combine(prof, "AppData", "LocalLow"), L.T("用户数据 (AppData\\LocalLow)"));
            ScanDirRoot(Path.Combine(local, "Programs"), L.T("用户程序目录"));
            ScanDirRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), L.T("公共数据 (ProgramData)"));
            ScanDirRoot(pf, "Program Files");
            ScanDirRoot(pf86, "Program Files (x86)");
            ScanDirRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "Common Files");
            ScanDirRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), "Common Files (x86)");
            ScanDirRoot(Path.Combine(local, "VirtualStore", "Program Files"), "VirtualStore");
            ScanDirRoot(Path.Combine(local, "VirtualStore", "Program Files (x86)"), "VirtualStore");

            // 开始菜单文件夹 + 指向安装目录的快捷方式
            string[] lnkRoots = {
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Path.Combine(roaming, @"Microsoft\Internet Explorer\Quick Launch"),
                Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
            };
            ScanDirRoot(lnkRoots[0], L.T("开始菜单文件夹"));
            ScanDirRoot(lnkRoots[1], L.T("开始菜单文件夹"));
            if (!instSure) return;
            Encoding latin = Encoding.GetEncoding(28591);
            var seenLnk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string r in lnkRoots)
            {
                if (string.IsNullOrEmpty(r) || !Directory.Exists(r)) continue;
                bool desk = r == lnkRoots[2] || r == lnkRoots[3];   // 桌面上可能放着整个资料库，快捷方式只会在最外两层
                var stack = new Stack<string>();
                stack.Push(r);
                while (stack.Count > 0)
                {
                    string d = stack.Pop();
                    try
                    {
                        if (!desk || d == r) foreach (string sub in Directory.GetDirectories(d)) stack.Push(sub);
                        foreach (string f in Directory.GetFiles(d, "*.lnk"))
                        {
                            Tick(f);
                            if (!seenLnk.Add(f)) continue;
                            try
                            {
                                byte[] b = File.ReadAllBytes(f);
                                if (b.Length > 1024 * 1024) continue;
                                string s1 = latin.GetString(b), s2 = Encoding.Unicode.GetString(b), s3 = b.Length > 1 ? Encoding.Unicode.GetString(b, 1, b.Length - 1) : "";
                                if (Trace.Mentions(s1) != null || Trace.Mentions(s2) != null || Trace.Mentions(s3) != null) AddPath(f, L.T("快捷方式"));
                                else ScanLinkUrl(f, s2 + "\n" + s3);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch { }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }
        }

        // ================= 组件、系统改动 =================

        static readonly Regex ComRx = new Regex(@"^(.*\\(?:CLSID|TypeLib|AppID)\\(\{[0-9A-F\-]{36}\}))(?:\\|$)", RegexOptions.IgnoreCase);

        static readonly HashSet<string> SharedClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "*", "directory", "folder", "drive", "allfilesystemobjects", "systemfileassociations", "applications", "unknown", "lnkfile",
            "exefile", "dllfile", "txtfile", "http", "https", "ftp", "mailto", "desktopbackground", "libraryfolder", "network", "printers"
        };

        /// <summary>动作项所在的类型如果是这个程序自己注册的（全部打开命令都指向它），返回整个类型项，否则 null。</summary>
        string OwnClass(string hive, string verb)
        {
            Match m = Regex.Match(verb, @"^(.*\\Classes\\(?:WOW6432Node\\)?(Applications\\)?([^\\]+))\\shell\\[^\\]+$", RegexOptions.IgnoreCase);
            if (!m.Success || m.Groups[3].Value.StartsWith(".") || (!m.Groups[2].Success && SharedClasses.Contains(m.Groups[3].Value))) return null;
            try
            {
                using (var bk = OpenHive(hive))
                using (var sh = bk.OpenSubKey(m.Groups[1].Value + "\\shell"))
                    foreach (string v in sh.GetSubKeyNames())
                        using (var c = sh.OpenSubKey(v + "\\command"))
                            if (c != null && Trace.Mentions(c.GetValue("") as string ?? "") == null) return null;
                return m.Groups[1].Value;
            }
            catch { return null; }
        }

        static IEnumerable<string> OtherUsers()
        {
            var l = new List<string>();
            try
            {
                string me = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                using (var bk = OpenHive("HKU"))
                    if (bk != null) l.AddRange(bk.GetSubKeyNames().Where(s => Regex.IsMatch(s, @"^S-1-5-21-[\d\-]+$") && s != me));
            }
            catch { }
            return l;
        }

        /// <summary>开始菜单使用记录里的路径（ROT13 编码，Program Files 用固定编号表示）。</summary>
        static string UsagePath(string n)
        {
            var c = n.ToCharArray();
            for (int i = 0; i < c.Length; i++)
            {
                if (c[i] >= 'a' && c[i] <= 'z') c[i] = (char)('a' + (c[i] - 'a' + 13) % 26);
                else if (c[i] >= 'A' && c[i] <= 'Z') c[i] = (char)('A' + (c[i] - 'A' + 13) % 26);
            }
            return new string(c).Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86))
                                .Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        }

        /// <summary>组件编号和文件类型在别处的登记：右键菜单扩展、图标叠加、浏览器扩展、打开方式列表、已注册应用。</summary>
        void ScanComponents()
        {
            if (!instSure) return;
            string[] handlers = {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Browser Helper Objects",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Explorer\Browser Helper Objects", @"SOFTWARE\Microsoft\Active Setup\Installed Components"
            };
            string[] approved = {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellExecuteHooks",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\ShellServiceObjectDelayLoad"
            };
            foreach (string hive in new[] { "HKCU", "HKLM" })
                using (var bk = OpenHive(hive))
                {
                    if (guids.Count > 0)
                    {
                        var parents = handlers.ToList();
                        foreach (string c in new[] { "*", "Directory", @"Directory\Background", "Folder", "Drive", "AllFilesystemObjects", "lnkfile" })
                            foreach (string h in new[] { "ContextMenuHandlers", "PropertySheetHandlers", "DragDropHandlers", "CopyHookHandlers", "ColumnHandlers" })
                                parents.Add(@"SOFTWARE\Classes\" + c + @"\shellex\" + h);
                        foreach (string p in parents)
                            Each(bk, p, (k, sub) =>
                            {
                                using (var c = k.OpenSubKey(sub))
                                    if (guids.Contains(sub) || (c != null && guids.Contains(c.GetValue("") as string ?? ""))) AddKey(hive, p + "\\" + sub, L.T("登记了它的组件"));
                            });
                        foreach (string p in approved)
                            using (var k = Open(bk, p))
                                if (k != null)
                                    foreach (string n in k.GetValueNames())
                                        if (guids.Contains(n) || guids.Contains(k.GetValue(n) as string ?? ""))
                                            Add(new LeftoverItem { Kind = LeftKind.RegValue, Hive = hive, KeyPath = p, ValueName = n, Detail = L.T("登记了它的组件") });
                    }
                    if (progIds.Count > 0)
                        Each(bk, @"SOFTWARE\Classes", (k, sub) =>
                        {
                            if (!sub.StartsWith(".")) return;
                            using (var o = k.OpenSubKey(sub + "\\OpenWithProgids"))
                                if (o != null)
                                    foreach (string n in o.GetValueNames())
                                        if (progIds.Contains(n)) Add(new LeftoverItem { Kind = LeftKind.RegValue, Hive = hive, KeyPath = @"SOFTWARE\Classes\" + sub + "\\OpenWithProgids", ValueName = n, Detail = L.T("打开方式里的登记") });
                        });
                    using (var ra = Open(bk, @"SOFTWARE\RegisteredApplications"))
                        if (ra != null)
                            foreach (string n in ra.GetValueNames())
                            {
                                string cap = ra.GetValue(n) as string ?? "";
                                bool gone;
                                lock (addedKeys) gone = addedKeys.Any(a => a.StartsWith(hive + "\\", StringComparison.OrdinalIgnoreCase) && Util.IsUnder(cap, a.Substring(hive.Length + 1)));
                                if (gone || terms.Contains(n)) Add(new LeftoverItem { Kind = LeftKind.RegValue, Hive = hive, KeyPath = @"SOFTWARE\RegisteredApplications", ValueName = n, Detail = L.T("默认应用列表里的登记") });
                            }
                }
        }

        static RegistryKey Open(RegistryKey bk, string p) { try { return bk.OpenSubKey(p); } catch { return null; } }

        void Each(RegistryKey bk, string path, Action<RegistryKey, string> f)
        {
            using (var k = Open(bk, path))
                if (k != null)
                    foreach (string sub in k.GetSubKeyNames()) { Tick(path); try { f(k, sub); } catch (OperationCanceledException) { throw; } catch { } }
        }

        string badHost; // 已证实是它写入的主页网址

        /// <summary>它对系统的改动：浏览器策略与主页、代理、hosts、根证书、WMI。只列能证明是它改的；拿不准的默认不勾选。</summary>
        void ScanChanges()
        {
            if (!instSure) return;
            bool managed = Sys.Managed();
            string[] browsers = { @"Google\Chrome", @"Chromium", @"Microsoft\Edge", @"BraveSoftware\Brave", @"Mozilla\Firefox" };
            foreach (string hive in new[] { "HKLM", "HKCU" })
                using (var bk = OpenHive(hive))
                {
                    foreach (string b in browsers)
                    {
                        var vals = new List<string[]>();
                        ReadValues(bk, @"SOFTWARE\Policies\" + b, vals, 0);
                        if (!vals.Any(v => Trace.HasWord(v[2]))) continue;
                        foreach (var v in vals)
                        {
                            bool sure = Trace.HasWord(v[2]);
                            if (sure && v[2].Contains("://")) badHost = Host(v[2]);
                            bool hijack = Regex.IsMatch(v[0] + "\\" + v[1], "Homepage|NewTab|RestoreOnStartup|DefaultSearch|ExtensionInstallForcelist|ExtensionSettings|Proxy", RegexOptions.IgnoreCase);
                            if (!sure && !hijack) continue;
                            Add(new LeftoverItem
                            {
                                Kind = LeftKind.RegValue, Hive = hive, KeyPath = v[0], ValueName = v[1], Checked = !managed,
                                Detail = (sure ? L.T("强制设置浏览器: ") : L.T("与它写入的浏览器设置在一起: ")) + v[2],
                                Warn = managed ? L.T("这台电脑由单位管理，可能是管理员设置的") : ""
                            });
                        }
                    }
                    using (var ie = Open(bk, @"SOFTWARE\Microsoft\Internet Explorer\Main"))
                        if (ie != null)
                            foreach (string n in new[] { "Start Page", "Search Page", "Default_Page_URL", "Default_Search_URL" })
                                if (Trace.HasWord(ie.GetValue(n) as string)) Add(new LeftoverItem { Kind = LeftKind.RegValue, Hive = hive, KeyPath = @"SOFTWARE\Microsoft\Internet Explorer\Main", ValueName = n, Detail = L.F("主页被改成 {0}，将恢复 Windows 默认", ie.GetValue(n)) });
                }

            using (var bk = OpenHive("HKCU"))
            using (var k = Open(bk, Sys.InetKey))
                if (k != null)
                {
                    string srv = k.GetValue("ProxyServer") as string ?? "", pac = k.GetValue("AutoConfigURL") as string ?? "";
                    bool on = k.GetValue("ProxyEnable") is int && (int)k.GetValue("ProxyEnable") != 0;
                    int port = Sys.LocalProxyPort();
                    var it = new LeftoverItem { Kind = LeftKind.Proxy, Hive = "HKCU", KeyPath = Sys.InetKey, ValueName = on && srv.Length > 0 ? srv : pac };
                    if (Trace.ProxyOwner != null && on) { it.Detail = L.F("由 {0} 接管上网，将改回直接连接", Path.GetFileName(Trace.ProxyOwner)); Add(it); }
                    else if ((on && Trace.HasWord(srv)) || Trace.HasWord(pac)) { it.Detail = L.T("指向它的服务器，将改回直接连接"); Add(it); }
                    else if (port > 0 && (app.Suspect != null || Trace.Owned.Count > 1) && Sys.ListenerPid(port) == 0)
                    {
                        it.Detail = L.F("指向本机 {0} 端口", port);
                        it.Warn = L.T("这个代理没有程序在运行，会导致浏览器上不了网。不是你自己设的，就可以清掉");
                        it.Checked = false;
                        Add(it);
                    }
                }

            try
            {
                string hosts = Sys.HostsPath;
                if (File.Exists(hosts))
                    foreach (string l in Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(hosts)).Split('\n'))
                    {
                        byte[] raw = Encoding.GetEncoding(28591).GetBytes(l.TrimEnd('\r'));
                        string t = Encoding.UTF8.GetString(raw).Trim();
                        if (t.Length == 0 || t.StartsWith("#") || !Trace.HasWord(t)) continue;
                        Add(new LeftoverItem { Kind = LeftKind.Hosts, FsPath = hosts, ValueName = t, Raw = raw, Detail = L.T("它改写的网址指向，将删掉这一行") });
                    }
            }
            catch { }

            foreach (var c in Sys.RootCerts())
                if (Trace.HasWord(c.Subject) || (publisher != null && Sys.Fold(publisher).Length >= 5 && Sys.Fold(c.Subject).Contains(Sys.Fold(publisher))))
                    Add(new LeftoverItem { Kind = LeftKind.Cert, Hive = c.Store, FsPath = c.Thumb, ValueName = c.Subject, Raw = c.Raw, Detail = L.T("它装入的根证书，可用来监看加密网页") });

            foreach (var w in Sys.WmiConsumers())
                if (Trace.Mentions(w.Command) != null) Add(new LeftoverItem { Kind = LeftKind.Wmi, FsPath = w.Path, ValueName = w.Name, Detail = L.F("隐藏的自启动: {0}", w.Command.Trim()) });
        }

        static string Host(string url)
        {
            Uri u;
            return Uri.TryCreate(url.Trim(), UriKind.Absolute, out u) ? u.Host : null;
        }

        static void ReadValues(RegistryKey bk, string path, List<string[]> to, int depth)
        {
            using (var k = Open(bk, path))
            {
                if (k == null) return;
                foreach (string n in k.GetValueNames()) to.Add(new[] { path, n, Convert.ToString(k.GetValue(n)) });
                if (depth < 3) foreach (string s in k.GetSubKeyNames()) ReadValues(bk, path + "\\" + s, to, depth + 1);
            }
        }

        static readonly Regex LnkUrl = new Regex(@"https?://[^\s""\0]+", RegexOptions.IgnoreCase);

        /// <summary>浏览器快捷方式目标后面被加上的网址。</summary>
        void ScanLinkUrl(string lnk, string text)
        {
            if (!Regex.IsMatch(text, @"\\(chrome|msedge|firefox|iexplore|brave|360chrome|360se|qqbrowser|opera)\.exe", RegexOptions.IgnoreCase)) return;
            foreach (Match m in LnkUrl.Matches(text))
            {
                if (!Trace.HasWord(m.Value) && (badHost == null || !string.Equals(Host(m.Value), badHost, StringComparison.OrdinalIgnoreCase))) continue;
                Add(new LeftoverItem { Kind = LeftKind.LinkArgs, FsPath = lnk, Detail = L.F("浏览器快捷方式被加上网址 {0}，将去掉网址、保留快捷方式", Host(m.Value)) });
                return;
            }
        }

        static readonly HashSet<string> PersonalExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".md", ".note", ".enex", ".sav", ".save", ".db", ".sqlite", ".sqlite3", ".kdbx", ".psd", ".mp4", ".mov"
        };

        /// <summary>数据文件夹里有没有像是用户自己产生的内容。</summary>
        static bool HasPersonalData(string dir)
        {
            int seen = 0;
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0 && seen < 5000)
            {
                try
                {
                    foreach (var x in new DirectoryInfo(stack.Pop()).EnumerateFileSystemInfos())
                    {
                        seen++;
                        if ((x.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (x is FileInfo) { if (PersonalExt.Contains(x.Extension)) return true; }
                        else if (x.Name.IndexOf("cache", StringComparison.OrdinalIgnoreCase) < 0) stack.Push(x.FullName);
                    }
                }
                catch { }
            }
            return false;
        }

        /// <summary>去重：整项已在清单里的，不再重复列出它下面的值和子项。</summary>
        List<LeftoverItem> Tidy()
        {
            var keys = items.Where(i => i.Kind == LeftKind.RegKey).Select(i => i.Hive + "\\" + i.KeyPath).ToList();
            var set = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var r = new List<LeftoverItem>();
            foreach (var it in items)
            {
                if (it.KeyPath != null && it.Kind != LeftKind.Proxy)
                {
                    string p = it.Hive + "\\" + it.KeyPath;
                    if (it.Kind == LeftKind.RegKey) p = p.Substring(0, p.LastIndexOf('\\'));
                    bool under = false;
                    for (; p.Length > 5; p = p.Substring(0, p.LastIndexOf('\\'))) { if (set.Contains(p)) { under = true; break; } if (p.IndexOf('\\') < 0) break; }
                    if (under) continue;
                }
                if (seen.Add(it.Display)) r.Add(it);
            }
            foreach (string f in Trace.ExeNames) AddPrefetch(f, r);
            return r;
        }

        void AddPrefetch(string exe, List<LeftoverItem> to)
        {
            // 只清理名称足够独特的程序，避免把 setup.exe 之类的共用记录算进来
            if (Blacklist.Contains(Path.GetFileNameWithoutExtension(exe)) || exe.Length < 9 || Regex.IsMatch(exe, "^(unins|setup|install|update)", RegexOptions.IgnoreCase)) return;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir, exe + "-*.pf"))
                    to.Add(new LeftoverItem { Kind = LeftKind.File, FsPath = f, SysFile = true, App = app, Size = new FileInfo(f).Length, Detail = L.T("Windows 记下的运行痕迹") });
            }
            catch { }
        }
    }
}
