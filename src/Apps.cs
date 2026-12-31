using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GeekCleaner
{
    enum AppKind { Machine64, Machine32, User, Portable, Store }

    class AppEntry
    {
        public string Name = "", Version = "", Publisher = "", InstallDate = "";
        public string InstallLocation, UninstallString, ModifyPath, DisplayIcon;
        public string KeyName, RegHive, RegPath, PackageFullName, IconKey;
        public bool LocationGuessed, IsMsi;
        public long Size = -1;
        public AppKind Kind;
        public object IconImg; // 界面层缓存的图标 (System.Drawing.Image)
        public DateTime LastUsed = DateTime.MinValue; // 来自系统的启动记录；MinValue 表示没有记录
        public int RunCount;
        public int Advice;            // 0 无, 1 建议卸载, 2 可考虑卸载, 3 常用, 4 驱动/运行库
        public string AdviceText = "", AdviceWhy = "";
        // 0.6 新增：功能识别、重要级别、平台信息
        public string Category = "", Function = "", ImportanceWhy = "", Description = "";
        public int Importance = 2;    // 0 核心·勿删, 1 重要, 2 一般, 3 可清理
        public string Launcher, AppId, MainExe; // Launcher: "Steam" 等；MainExe: 主程序路径
        public string KeptDir;                 // 登记的位置是平台或游戏库：不会整个删除
        public string Manifest;                // Steam 游戏的安装记录文件
        public string LocationNote = "";        // 安装位置的来源说明
        public bool DetailsLoaded;

        public string Suspect;                 // 劫持、注入等可疑行为；null 表示没有发现
        public string ImportanceText { get { return Suspect != null ? L.T("可疑") : Knowledge.LevelNames[Math.Max(0, Math.Min(3, Importance))]; } }
        public string FunctionText { get { return Category.Length == 0 ? Function : L.F("{0}｜{1}", Knowledge.Show(Category), Function); } }

        public int IdleDays { get { return LastUsed == DateTime.MinValue ? -1 : Math.Max(0, (int)(DateTime.Now - LastUsed).TotalDays); } }

        public string UsedText
        {
            get
            {
                int d = IdleDays;
                if (d < 0) return L.T("无记录");
                if (d == 0) return L.T("今天");
                if (d < 60) return L.F("{0} 天前", d);
                if (d < 730) return L.F("{0} 个月前", (d / 30));
                return L.F("{0} 年前", (d / 365));
            }
        }

        public string KindText
        {
            get
            {
                switch (Kind)
                {
                    case AppKind.Machine64: return L.T("64 位");
                    case AppKind.Machine32: return L.T("32 位");
                    case AppKind.User: return L.T("当前用户");
                    case AppKind.Portable: return L.T("便携/未注册");
                    default: return L.T("商店应用");
                }
            }
        }
    }

    static class AppScanner
    {
        const string UN = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        const string UN32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

        public static List<AppEntry> ScanAll()
        {
            var list = new List<AppEntry>();
            ReadUninstall(list, RegistryHive.LocalMachine, "HKLM", UN, AppKind.Machine64);
            ReadUninstall(list, RegistryHive.LocalMachine, "HKLM", UN32, AppKind.Machine32);
            ReadUninstall(list, RegistryHive.CurrentUser, "HKCU", UN, AppKind.User);
            ReadUninstall(list, RegistryHive.CurrentUser, "HKCU", UN32, AppKind.User);
            ValidateGuesses(list);
            try { ScanPortable(list); } catch { }
            try { ScanStore(list); } catch { }
            try { Usage.Fill(list); } catch { }
            Guard.KnownApps = list;
            foreach (var a in list) { Advise(a); Knowledge.Classify(a); }
            return list;
        }

        static readonly Regex KeepName = new Regex(@"redistributable|runtime|driver|驱动|\.net|webview|visual c\+\+|windows sdk|update health|chipset|firmware|运行库|运行时",
            RegexOptions.IgnoreCase);
        static readonly Regex KeepPub = new Regex(@"\bintel\b|nvidia|advanced micro|realtek|\bamd\b", RegexOptions.IgnoreCase);

        /// <summary>综合使用频率与占用大小，给出是否值得卸载的建议。</summary>
        public static void Advise(AppEntry a)
        {
            a.Advice = 0; a.AdviceText = ""; a.AdviceWhy = "";
            if (KeepName.IsMatch(a.Name) || KeepPub.IsMatch(a.Publisher))
            {
                a.Advice = 4; a.AdviceText = L.T("驱动/运行库"); a.AdviceWhy = L.T("属于驱动或运行库，其他程序可能依赖它，建议保留");
                return;
            }
            int d = a.IdleDays;
            if (d < 0) return;
            // 系统自带的微软商店应用（应用商店、记事本等）不给卸载建议
            bool builtIn = a.Kind == AppKind.Store && a.Publisher.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0;
            if (builtIn && d > 30) return;
            const long MB = 1024 * 1024;
            if (d >= 180 && a.Size >= 500 * MB) { a.Advice = 1; a.AdviceText = L.T("建议卸载"); a.AdviceWhy = L.T("超过半年没有启动过，且占用空间较大"); }
            else if (d >= 180) { a.Advice = 2; a.AdviceText = L.T("可考虑卸载"); a.AdviceWhy = L.T("超过半年没有启动过"); }
            else if (d >= 90 && a.Size >= 1024 * MB) { a.Advice = 2; a.AdviceText = L.T("可考虑卸载"); a.AdviceWhy = L.T("三个月以上没有启动过，且占用超过 1 GB"); }
            else if (d <= 30) { a.Advice = 3; a.AdviceText = L.T("常用"); a.AdviceWhy = L.T("最近一个月内使用过"); }
        }

        static int Int(RegistryKey k, string name)
        {
            object v = k.GetValue(name);
            return v is int ? (int)v : 0;
        }

        static string Str(RegistryKey k, string name)
        {
            object v = k.GetValue(name);
            return v == null ? null : v.ToString().Trim();
        }

        static void ReadUninstall(List<AppEntry> list, RegistryHive hive, string hiveName, string path, AppKind kind)
        {
            try
            {
                using (var bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (var k = bk.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string sub in k.GetSubKeyNames())
                    {
                        try
                        {
                            using (var s = k.OpenSubKey(sub))
                            {
                                if (s == null) continue;
                                string name = Str(s, "DisplayName");
                                if (string.IsNullOrWhiteSpace(name)) continue;
                                if (Int(s, "SystemComponent") == 1) continue;
                                if (s.GetValue("ParentKeyName") != null) continue;

                                var a = new AppEntry();
                                a.Name = name;
                                a.Version = Str(s, "DisplayVersion") ?? "";
                                a.Publisher = Str(s, "Publisher") ?? "";
                                a.UninstallString = Str(s, "UninstallString");
                                a.ModifyPath = Str(s, "ModifyPath");
                                a.DisplayIcon = Str(s, "DisplayIcon");
                                a.KeyName = sub;
                                a.RegHive = hiveName;
                                a.RegPath = path + "\\" + sub;
                                a.Kind = kind;
                                a.IsMsi = Int(s, "WindowsInstaller") == 1 ||
                                          (a.UninstallString != null && a.UninstallString.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0 && sub.StartsWith("{"));
                                int kb = Int(s, "EstimatedSize");
                                if (kb > 0) a.Size = (long)kb * 1024;
                                string d = Str(s, "InstallDate");
                                if (d != null && d.Length == 8 && d.All(char.IsDigit))
                                    a.InstallDate = d.Substring(0, 4) + "-" + d.Substring(4, 2) + "-" + d.Substring(6, 2);
                                string regLoc = Str(s, "InstallLocation");
                                if (sub.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase)) ResolveSteam(a, sub.Substring(10).Trim(), regLoc);
                                else GuessLocation(a, regLoc);
                                list.Add(a);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Steam 游戏：安装目录只从 Steam 自己的清单 (appmanifest) 或注册表里写明、且位于 steamapps\common 下的目录取得，
        /// 绝不从卸载命令（"…\steam.exe" steam://uninstall/…）或图标位置推断 —— 那样会得到 Steam 根目录（2026-12-05 事故）。
        /// </summary>
        static void ResolveSteam(AppEntry a, string appId, string regLoc)
        {
            a.Launcher = "Steam";
            a.AppId = appId;
            SteamManifest m = null;
            try { m = Guard.FindSteamManifest(appId); } catch { }
            if (m != null)
            {
                string p = Util.Norm(m.FullPath);
                if (p != null && Directory.Exists(p) && Guard.CheckWholeDirQuiet(p))
                {
                    a.InstallLocation = p;
                    a.LocationNote = L.T("来自 Steam 游戏清单");
                }
                a.Manifest = Path.Combine(m.Library, "steamapps", "appmanifest_" + appId + ".acf");
                if (m.SizeOnDisk > 0) a.Size = m.SizeOnDisk;
                if (m.LastPlayed > a.LastUsed) a.LastUsed = m.LastPlayed;
                if (a.InstallDate.Length == 0 && m.LastUpdated != DateTime.MinValue) a.InstallDate = m.LastUpdated.ToString("yyyy-MM-dd");
            }
            if (a.InstallLocation == null)
            {
                string loc = Util.Norm(regLoc);
                if (loc != null && Directory.Exists(loc) && loc.IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    Util.IsSafePath(loc) && Guard.CheckWholeDirQuiet(loc))
                {
                    a.InstallLocation = loc;
                    a.LocationNote = L.T("来自卸载注册表项");
                }
            }
            if (a.InstallLocation == null) a.LocationNote = L.T("Steam 里已没有这个游戏的文件（只剩卸载条目）");
        }

        static void GuessLocation(AppEntry a, string regLoc)
        {
            string loc = Util.Norm(regLoc);
            if (loc != null && Util.IsSafePath(loc) && Directory.Exists(loc) && !Guard.IsLauncherRoot(loc))
            {
                a.InstallLocation = loc;
                a.LocationNote = L.T("来自卸载注册表项");
                return;
            }
            if (loc != null && Directory.Exists(loc) && Guard.IsLauncherRoot(loc)) { a.KeptDir = loc; a.LocationNote = L.T("平台或游戏库，不会整个删除"); }
            // 注册表没写安装位置：从图标或卸载程序所在目录推断。
            // 推断必须同时满足：不是平台/系统“宿主”转交的卸载（steam://、msiexec 等）、文件夹名和程序名相像、
            // 文件夹不是平台目录且里面没有装着别的程序。否则宁可不知道安装位置，也不能猜错（猜错会删错东西）。
            string exe, args;
            bool hosted = Util.SplitCommand(a.UninstallString, out exe, out args) && Guard.IsHostedUninstall(exe, args);
            var cands = new List<string>();
            if (a.DisplayIcon != null)
                cands.Add(Regex.Replace(a.DisplayIcon.Trim().Trim('"'), @",\s*-?\d+$", "").Trim('"'));
            if (exe != null && !hosted) cands.Add(exe);
            foreach (string c in cands)
            {
                string f = Util.Norm(c);
                if (f == null || !File.Exists(f)) continue;
                if (Guard.IsHostedUninstall(f, null)) continue;
                string dir = Path.GetDirectoryName(f);
                if (dir == null || !Util.IsSafePath(dir) || Guard.IsLauncherRoot(dir)) continue;
                if (!Guard.NameLike(dir, a)) continue;
                a.InstallLocation = dir;
                a.LocationGuessed = true;
                a.LocationNote = L.F("根据{0}位置推断", (c == exe ? L.T("卸载程序") : L.T("图标")));
                return;
            }
        }

        /// <summary>同一个推断目录被多个程序共用时，说明它是公共目录，不是任何一个程序的安装目录。</summary>
        static void ValidateGuesses(List<AppEntry> list)
        {
            var byLoc = list.Where(a => a.InstallLocation != null).GroupBy(a => a.InstallLocation, StringComparer.OrdinalIgnoreCase);
            foreach (var g in byLoc)
            {
                if (g.Count() < 2) continue;
                foreach (var a in g)
                    if (a.LocationGuessed) { a.InstallLocation = null; a.LocationGuessed = false; a.LocationNote = L.T("推断出的目录被多个程序共用，已放弃推断"); }
            }
            // 推断目录里装着另一个程序（有明确安装目录）的，也放弃
            foreach (var a in list.Where(x => x.LocationGuessed).ToList())
                foreach (var o in list)
                    if (o != a && o.InstallLocation != null && !o.LocationGuessed &&
                        !string.Equals(o.InstallLocation, a.InstallLocation, StringComparison.OrdinalIgnoreCase) &&
                        Util.IsUnder(o.InstallLocation, a.InstallLocation))
                    { a.InstallLocation = null; a.LocationGuessed = false; a.LocationNote = L.T("推断出的目录里装着其他程序，已放弃推断"); break; }
        }

        static readonly HashSet<string> GenericExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "launcher", "update", "updater", "setup", "install", "installer", "uninstall", "unins000", "uninst", "helper",
            "crashpad_handler", "crashreporter", "crashhandler", "unitycrashhandler64", "unitycrashhandler32", "notification_helper",
            "elevation_service", "vc_redist.x64", "vc_redist.x86", "dxsetup", "dotnetfx", "service", "server", "client",
            "game", "start", "run", "main", "app", "cefsharp.browsersubprocess", "qtwebengineprocess", "7z", "python", "pythonw"
        };

        /// <summary>
        /// 后台补充详细信息：主程序、文件说明、开发公司、安装时间、最近使用（Prefetch）、大小。
        /// prefetch: 程序名(大写, 不含扩展名) → 最后运行时间。
        /// </summary>
        public static void Enrich(AppEntry a, Dictionary<string, DateTime> prefetch)
        {
            if (a.Kind == AppKind.Store || a.InstallLocation == null || !Directory.Exists(a.InstallLocation)) { a.DetailsLoaded = true; return; }
            string best = null;
            DateTime pf = DateTime.MinValue;
            var exes = new List<string>();
            try
            {
                var stack = new Stack<Tuple<string, int>>();
                stack.Push(Tuple.Create(a.InstallLocation, 0));
                int dirs = 0;
                while (stack.Count > 0 && dirs < 80 && exes.Count < 400)
                {
                    var t = stack.Pop();
                    dirs++;
                    try
                    {
                        foreach (string e in Directory.EnumerateFiles(t.Item1, "*.exe")) exes.Add(e);
                        if (t.Item2 < 3)
                            foreach (string d in Directory.EnumerateDirectories(t.Item1))
                            {
                                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                                stack.Push(Tuple.Create(d, t.Item2 + 1));
                            }
                    }
                    catch { }
                }
            }
            catch { }
            if (a.DisplayIcon != null)
            {
                string ic = Util.Norm(Regex.Replace(a.DisplayIcon.Trim().Trim('"'), @",\s*-?\d+$", ""));
                if (ic != null && ic.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(ic) && Util.IsUnder(ic, a.InstallLocation)) best = ic;
            }
            string top = Path.GetFileName(a.InstallLocation);
            foreach (string e in exes)
            {
                string n = Path.GetFileNameWithoutExtension(e);
                if (GenericExe.Contains(n) || n.IndexOf("unins", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("crash", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                DateTime t;
                if (prefetch != null && prefetch.TryGetValue(n.ToUpperInvariant(), out t) && t > pf) pf = t;
                if (best == null && (string.Equals(n, top, StringComparison.OrdinalIgnoreCase) || Guard.NameLike(n, a))) best = e;
            }
            if (best == null) best = exes.FirstOrDefault(e => !GenericExe.Contains(Path.GetFileNameWithoutExtension(e)) &&
                Path.GetFileNameWithoutExtension(e).IndexOf("unins", StringComparison.OrdinalIgnoreCase) < 0);
            a.MainExe = best;
            if (best != null)
            {
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(best);
                    string desc = (vi.FileDescription ?? "").Trim();
                    if (desc.Length > 0 && desc.Length <= 80) a.Description = desc;
                    if (a.Publisher.Length == 0) a.Publisher = (vi.CompanyName ?? "").Trim();
                    if (a.Version.Length == 0) a.Version = (vi.ProductVersion ?? "").Trim();
                }
                catch { }
            }
            if (pf > a.LastUsed) a.LastUsed = pf;
            if (a.InstallDate.Length == 0)
            {
                try { a.InstallDate = Directory.GetCreationTime(a.InstallLocation).ToString("yyyy-MM-dd"); } catch { }
            }
            if (a.Size < 0 && !a.LocationGuessed)
                a.Size = Util.DirSize(a.InstallLocation, System.Threading.CancellationToken.None);
            a.DetailsLoaded = true;
        }

        /// <summary>读取 Windows 预读取记录 (C:\Windows\Prefetch)：程序名 → 最后运行时间。需要管理员权限，读不到返回空表。</summary>
        public static Dictionary<string, DateTime> ReadPrefetch()
        {
            var d = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
                foreach (string f in Directory.GetFiles(dir, "*.pf"))
                {
                    string n = Path.GetFileNameWithoutExtension(f);
                    int dash = n.LastIndexOf('-');
                    if (dash <= 0) continue;
                    n = n.Substring(0, dash);
                    if (n.EndsWith(".EXE", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                    DateTime t = File.GetLastWriteTime(f);
                    DateTime old;
                    if (!d.TryGetValue(n, out old) || t > old) d[n] = t;
                }
            }
            catch { }
            return d;
        }

        // ---------- 便携 / 未注册程序 ----------

        static readonly HashSet<string> SkipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "Users", "Program Files", "Program Files (x86)", "ProgramData", "PerfLogs", "Recovery",
            "System Volume Information", "Documents and Settings", "Config.Msi", "MSOCache", "Windows.old",
            "Common Files", "Internet Explorer", "ModifiableWindowsApps", "Reference Assemblies", "MSBuild",
            "dotnet", "Uninstall Information", "WindowsApps", "WindowsPowerShell", "Application Verifier",
            "Downloads", "Download", L.T("下载"), "Documents", L.T("文档"), "Desktop", L.T("桌面"), "Backup", "Backups", L.T("备份"),
            "Temp", "tmp", "Drivers", "Intel", "AMD", "NVIDIA", "Package Cache", "Packages", "Installer",
            "OneDriveTemp", "found.000", "GeekCleaner"
        };

        static void ScanPortable(List<AppEntry> list)
        {
            var known = list.Where(a => a.InstallLocation != null).Select(a => a.InstallLocation).ToList();
            var roots = new List<string>();
            Action<string> addRoot = delegate(string p)
            {
                p = Util.Norm(p);
                if (p != null && Directory.Exists(p) && !roots.Contains(p, StringComparer.OrdinalIgnoreCase)) roots.Add(p);
            };
            addRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            addRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            addRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
            string[] containers = { "", "Program Files", "Program Files (x86)", "Games", "Game", L.T("游戏"), "Software", L.T("软件"),
                                    "Tools", L.T("工具"), "Apps", @"SteamLibrary\steamapps\common", @"Steam\steamapps\common",
                                    "Epic Games", "WeGameApps" };
            foreach (string d in Util.FixedDrives())
                foreach (string c in containers)
                    addRoot(c == "" ? d : d + c);

            var rootSet = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); } catch { continue; }
                foreach (string dir in dirs)
                {
                    try
                    {
                        string name = Path.GetFileName(dir);
                        if (rootSet.Contains(dir) || SkipNames.Contains(name)) continue;
                        if (name.StartsWith("$") || name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                        FileAttributes at = File.GetAttributes(dir);
                        if ((at & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                        if (!Util.IsSafePath(dir)) continue;
                        if (known.Any(k => Util.IsUnder(k, dir) || Util.IsUnder(dir, k))) continue;
                        // 是其他容器目录的上级（例如 D:\Steam 包含 steamapps\common）则跳过
                        if (roots.Any(r => Util.IsUnder(r, dir))) continue;
                        string exe = PickExe(dir, name);
                        if (exe != null) { AddPortable(list, known, dir, name, name, exe); continue; }
                        // 顶层没有 exe：多半是厂商文件夹（如 Tencent、EA），把其下每个含 exe 的子文件夹单独列出
                        int n = 0;
                        foreach (string sub in Directory.GetDirectories(dir))
                        {
                            if (++n > 40) break;
                            string sn = Path.GetFileName(sub);
                            if (SkipNames.Contains(sn)) continue;
                            if (known.Any(k => Util.IsUnder(k, sub) || Util.IsUnder(sub, k))) continue;
                            string se = PickExe(sub, sn);
                            if (se != null) AddPortable(list, known, sub, name + " \\ " + sn, sn, se);
                        }
                    }
                    catch { }
                }
            }
        }

        static void AddPortable(List<AppEntry> list, List<string> known, string dir, string display, string key, string exe)
        {
            if (!Util.IsSafePath(dir) || Guard.IsLauncherRoot(dir)) return;
            var a = new AppEntry();
            a.Name = display;
            a.Kind = AppKind.Portable;
            a.InstallLocation = dir;
            a.DisplayIcon = exe;
            a.KeyName = key;
            a.LocationNote = L.T("未登记的程序文件夹");
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(exe);
                a.Version = (vi.ProductVersion ?? vi.FileVersion ?? "").Trim();
                a.Publisher = (vi.CompanyName ?? "").Trim();
            }
            catch { }
            try { a.InstallDate = Directory.GetCreationTime(dir).ToString("yyyy-MM-dd"); } catch { }
            list.Add(a);
            known.Add(dir);
        }

        static string PickExe(string dir, string name)
        {
            string[] exes;
            try { exes = Directory.GetFiles(dir, "*.exe"); } catch { return null; }
            string best = null;
            foreach (string e in exes)
            {
                string n = Path.GetFileNameWithoutExtension(e);
                if (n.IndexOf("unins", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (n.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (n.IndexOf("crash", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return e;
                if (best == null) best = e;
            }
            return best;
        }

        // ---------- 应用商店 (UWP) 应用 ----------

        static void ScanStore(List<AppEntry> list)
        {
            string script =
                "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $m=@{}; " +
                // 用开始菜单里的名称作为友好显示名；没有的话去掉包名前面的发布者前缀
                "try { Get-StartApps | ForEach-Object { $f=($_.AppID -split '!')[0]; if(-not $m.ContainsKey($f)){ $m[$f]=$_.Name } } } catch {}; " +
                "Get-AppxPackage | Where-Object { -not $_.IsFramework -and " +
                "$_.SignatureKind -ne 'System' -and -not $_.NonRemovable -and -not $_.IsResourcePackage } | ForEach-Object { " +
                "$n=$m[$_.PackageFamilyName]; if(-not $n){ $n=($_.Name -replace '^[^.]*\\.','') }; " +
                "($n -replace '\\|',' ') + '|' + $_.PackageFullName + '|' + $_.Version + '|' + $_.Publisher + '|' + $_.InstallLocation }";
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            string output = Util.RunCapture("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + b64, Encoding.UTF8);
            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = line.Split('|');
                if (p.Length < 5 || p[0].Length == 0) continue;
                var a = new AppEntry();
                a.Name = p[0];
                a.PackageFullName = p[1];
                a.Version = p[2];
                a.InstallLocation = Util.Norm(p[4]);
                a.Publisher = StorePublisher(p[3]);
                string mDisp, mPub;
                ReadManifest(a.InstallLocation, out mDisp, out mPub);
                // 商店签名的包发布者是一串编号（CN=6099D0EF-...），改用清单里的发布者显示名
                if ((a.Publisher.Length == 0 || Regex.IsMatch(a.Publisher, @"^[0-9A-Fa-f]{8}-")) && mPub != null) a.Publisher = mPub;
                if (Regex.IsMatch(a.Publisher, @"^[0-9A-Fa-f]{8}-")) a.Publisher = "";
                // 开始菜单里没有名字时，包名去掉前缀可能只剩 App、Desktop 这类词，改用清单里的显示名
                if (a.Name.Length <= 8 && Regex.IsMatch(a.Name, @"^(App|Desktop|Client|Main|Application)$", RegexOptions.IgnoreCase))
                    a.Name = mDisp ?? p[1].Split('_')[0];
                a.Kind = AppKind.Store;
                a.KeyName = p[0];
                list.Add(a);
            }
        }

        static string StorePublisher(string dn)
        {
            foreach (string key in new[] { "O", "CN" })
            {
                Match m = Regex.Match(dn ?? "", @"(?:^|,\s*)" + key + @"=(""[^""]*""|[^,]+)");
                if (m.Success) return m.Groups[1].Value.Trim().Trim('"').Trim();
            }
            return (dn ?? "").Trim();
        }

        static void ReadManifest(string dir, out string display, out string publisher)
        {
            display = publisher = null;
            try
            {
                string f = dir == null ? null : Path.Combine(dir, "AppxManifest.xml");
                if (f == null || !File.Exists(f)) return;
                string x = File.ReadAllText(f);
                Match m = Regex.Match(x, @"<DisplayName>([^<]+)</DisplayName>");
                if (m.Success && !m.Groups[1].Value.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) display = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
                m = Regex.Match(x, @"<PublisherDisplayName>([^<]+)</PublisherDisplayName>");
                if (m.Success && !m.Groups[1].Value.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) publisher = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
            }
            catch { }
        }
    }
    /// <summary>从系统的启动记录 (UserAssist) 读取每个程序的启动次数和最后一次启动时间。</summary>
    static class Usage
    {
        static string Rot13(string s)
        {
            char[] c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++)
            {
                char ch = c[i];
                if (ch >= 'a' && ch <= 'z') c[i] = (char)('a' + (ch - 'a' + 13) % 26);
                else if (ch >= 'A' && ch <= 'Z') c[i] = (char)('A' + (ch - 'A' + 13) % 26);
            }
            return new string(c);
        }

        public static void Fill(List<AppEntry> apps)
        {
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            known["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            known["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            known["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            known["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.GetFolderPath(Environment.SpecialFolder.System);
            known["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);

            var entries = new List<Tuple<string, int, DateTime>>();
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist"))
            {
                if (k == null) return;
                foreach (string sub in k.GetSubKeyNames())
                {
                    using (var c = k.OpenSubKey(sub + @"\Count"))
                    {
                        if (c == null) continue;
                        foreach (string name in c.GetValueNames())
                        {
                            byte[] d = c.GetValue(name) as byte[];
                            if (d == null || d.Length < 68) continue;
                            long ft = BitConverter.ToInt64(d, 60);
                            if (ft <= 0) continue;
                            DateTime t;
                            try { t = DateTime.FromFileTime(ft); } catch { continue; }
                            string p = Rot13(name);
                            if (p.StartsWith("{"))
                            {
                                int e = p.IndexOf('}');
                                string basePath;
                                if (e > 0 && known.TryGetValue(p.Substring(0, e + 1), out basePath)) p = basePath + p.Substring(e + 1);
                            }
                            entries.Add(Tuple.Create(p, BitConverter.ToInt32(d, 4), t));
                        }
                    }
                }
            }

            foreach (var a in apps)
            {
                string fam = null;
                if (a.Kind == AppKind.Store && a.PackageFullName != null)
                {
                    string[] parts = a.PackageFullName.Split('_');
                    if (parts.Length >= 2) fam = parts[0] + "_" + parts[parts.Length - 1] + "!";
                }
                else if (a.InstallLocation == null) continue;
                foreach (var e in entries)
                {
                    bool hit = fam != null ? e.Item1.StartsWith(fam, StringComparison.OrdinalIgnoreCase) : Util.IsUnder(e.Item1, a.InstallLocation);
                    if (!hit) continue;
                    a.RunCount += e.Item2;
                    if (e.Item3 > a.LastUsed) a.LastUsed = e.Item3;
                }
            }
        }
    }
}
