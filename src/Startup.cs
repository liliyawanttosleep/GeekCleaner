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
    enum StartSource { RunUser, RunMachine, RunMachine32, FolderUser, FolderCommon, Task, Store, Service, None }

    /// <summary>一个开机启动项，或一个可以加入开机启动的程序（Candidate）。</summary>
    class StartupItem
    {
        public string Name = "", Command = "", Exe, Publisher = "", Function = "", Advice = "";
        public StartSource Source = StartSource.None;
        public bool Enabled, Candidate, AddedByUs, Missing, Keep, Locked, Hidden;
        public string ValueName;   // Run 键里的值名，或启动文件夹里的 .lnk 文件名
        public string LnkPath;     // 启动文件夹里的快捷方式
        public string TaskPath;    // 计划任务路径（\ 开头）
        public string StoreKey;    // 商店应用启动任务的注册表键（HKCU 下的相对路径）
        public int StoreState;
        public AppEntry App;
        public object IconImg;

        public string SourceText
        {
            get
            {
                switch (Source)
                {
                    case StartSource.RunUser: return L.T("登录时");
                    case StartSource.RunMachine: return L.T("登录时，所有用户");
                    case StartSource.RunMachine32: return L.T("登录时，所有用户");
                    case StartSource.FolderUser: return L.T("启动文件夹");
                    case StartSource.FolderCommon: return L.T("启动文件夹，所有用户");
                    case StartSource.Task: return L.T("计划任务");
                    case StartSource.Store: return L.T("商店应用");
                    case StartSource.Service: return L.T("开机时，后台服务");
                    default: return "";
                }
            }
        }

        /// <summary>后台服务和驱动：只列出来，不在这里改。</summary>
        public bool IsService { get { return Source == StartSource.Service; } }

        public string StateText { get { return Candidate ? L.T("未启动") : Missing ? L.T("已失效") : Enabled ? L.T("开机启动") : L.T("已禁用"); } }
    }

    /// <summary>
    /// 开机启动项管理。启用 / 禁用和任务管理器“启动应用”用的是同一个机制（StartupApproved 标记），
    /// 不删除原来的注册表值或快捷方式，随时可以恢复。加入开机启动 = 在当前用户的 Run 键里新增一项，并记在
    /// HKCU\Software\GeekCleaner\AddedStartup 下；取消勾选这类项时直接删除它。
    /// </summary>
    static class StartupManager
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        const string OursKey = @"Software\GeekCleaner\AddedStartup";
        const string StoreRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        static readonly Regex KeepCat = new Regex("驱动|安全防护|输入法|外设|硬件|系统组件|运行库|网盘同步|云盘同步", RegexOptions.Compiled);
        static readonly Regex KeepName = new Regex(@"SecurityHealth|Windows Defender|sysdiag|Huorong|火绒|360|Realtek|Intel|NVIDIA|AMD|Radeon|Synaptics|ELAN|IME|输入法|OneDrive|iCloud|Logitech|Razer", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string UserDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.Startup); } }
        public static string CommonDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup); } }

        public static List<StartupItem> Scan(List<AppEntry> apps)
        {
            var list = new List<StartupItem>();
            var ours = OurValues();
            ReadRun(list, Registry.CurrentUser, RunKey, StartSource.RunUser, "Run", ours);
            ReadRun(list, Registry.LocalMachine, RunKey, StartSource.RunMachine, "Run", null);
            ReadRun(list, Registry.LocalMachine, Run32Key, StartSource.RunMachine32, "Run32", null);
            ReadFolder(list, UserDir, Registry.CurrentUser, StartSource.FolderUser);
            ReadFolder(list, CommonDir, Registry.LocalMachine, StartSource.FolderCommon);
            try { ReadTasks(list); } catch { }
            try { ReadStore(list, apps); } catch { }
            try { ReadServices(list); } catch { }

            foreach (var it in list)
            {
                if (it.App == null) it.App = Match(it.Exe, apps);
                Describe(it);
                // 放在别处、但和可疑程序出自同一家公司
                if (it.App == null && !it.Keep && !it.Missing && !it.AddedByUs && !it.Locked && it.Publisher.Length > 0 && apps != null)
                {
                    var s = apps.FirstOrDefault(x => x.Suspect != null && string.Equals(x.Publisher, it.Publisher, StringComparison.OrdinalIgnoreCase));
                    if (s != null) it.Advice = L.F("和可疑的「{0}」同一家公司", s.Name);
                }
            }

            // 可以加入开机启动的其他桌面程序
            var used = new HashSet<string>(list.Where(i => i.Exe != null && !i.IsService).Select(i => i.Exe), StringComparer.OrdinalIgnoreCase);
            var usedApps = new HashSet<AppEntry>(list.Where(i => i.App != null && !i.IsService).Select(i => i.App));
            if (apps != null)
                foreach (var a in apps)
                {
                    if (a.Kind == AppKind.Store || a.MainExe == null || usedApps.Contains(a) || used.Contains(a.MainExe)) continue;
                    if (!File.Exists(a.MainExe)) continue;
                    if (Regex.IsMatch(a.Category ?? "", "运行库|驱动|系统组件")) continue;
                    used.Add(a.MainExe);
                    var c = new StartupItem { Candidate = true, Name = a.Name, Exe = a.MainExe, Command = "\"" + a.MainExe + "\"", App = a };
                    Describe(c);
                    list.Add(c);
                }
            return list;
        }

        /// <summary>开机自动运行的第三方服务和驱动。Windows 目录里只列没有签名的。</summary>
        static void ReadServices(List<StartupItem> list)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using (var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            {
                if (root == null) return;
                foreach (string n in root.GetSubKeyNames())
                    try
                    {
                        using (var k = root.OpenSubKey(n))
                        {
                            object start = k == null ? null : k.GetValue("Start");
                            if (!(start is int) || (int)start > 2) continue;     // 只要自动启动的
                            string cmd = Sys.ServiceCommand(k);
                            int bar = cmd.LastIndexOf(" | ", StringComparison.Ordinal);
                            string s = (bar >= 0 ? cmd.Substring(bar + 3) : cmd).Trim();
                            if (s.Length == 0) continue;
                            if (s.StartsWith(@"\??\")) s = s.Substring(4);
                            if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = win + s.Substring(11);
                            else if (s.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) s = win + "\\" + s;
                            string exe = ExeOf(s) ?? Util.Norm(Environment.ExpandEnvironmentVariables(s));
                            if (exe == null || !File.Exists(exe)) continue;
                            if (Util.IsUnder(exe, win) && Sys.IsSigned(exe)) continue;
                            string name = k.GetValue("DisplayName") as string;
                            if (string.IsNullOrEmpty(name) || name.StartsWith("@")) name = n;
                            list.Add(new StartupItem { Name = name, Source = StartSource.Service, ValueName = n, Command = s, Exe = exe, Enabled = true, Hidden = Util.IsUnder(exe, win) });
                        }
                    }
                    catch { }
            }
        }

        static HashSet<string> OurValues()
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { using (var k = Registry.CurrentUser.OpenSubKey(OursKey)) if (k != null) foreach (string n in k.GetValueNames()) s.Add(n); } catch { }
            return s;
        }

        static bool? ApprovedState(RegistryKey hive, string sub, string name)
        {
            try
            {
                using (var k = hive.OpenSubKey(Approved + sub))
                {
                    var b = k == null ? null : k.GetValue(name) as byte[];
                    if (b == null || b.Length == 0) return null;
                    return (b[0] & 1) == 0;   // 02 / 06 启用，03 / 07 禁用
                }
            }
            catch { return null; }
        }

        static void ReadRun(List<StartupItem> list, RegistryKey hive, string path, StartSource src, string approvedSub, HashSet<string> ours)
        {
            try
            {
                using (var k = hive.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string n in k.GetValueNames())
                    {
                        if (n.Length == 0) continue;
                        string cmd = Convert.ToString(k.GetValue(n) ?? "");
                        if (cmd.Trim().Length == 0) continue;
                        var it = new StartupItem { Name = n, ValueName = n, Command = cmd, Source = src };
                        bool? st = ApprovedState(hive, approvedSub, n);
                        it.Enabled = st ?? true;
                        it.Exe = ExeOf(cmd);
                        it.AddedByUs = ours != null && ours.Contains(n);
                        list.Add(it);
                    }
                }
            }
            catch { }
        }

        static void ReadFolder(List<StartupItem> list, string dir, RegistryKey hive, StartSource src)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir))
                {
                    string fn = Path.GetFileName(f);
                    if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var it = new StartupItem { Name = Path.GetFileNameWithoutExtension(f), ValueName = fn, LnkPath = f, Source = src };
                    string target = f, args = "";
                    if (fn.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) ResolveLnk(f, out target, out args);
                    it.Exe = Util.Norm(target);
                    it.Command = (target ?? f) + (args.Length > 0 ? " " + args : "");
                    bool? st = ApprovedState(hive, "StartupFolder", fn);
                    it.Enabled = st ?? true;
                    list.Add(it);
                }
            }
            catch { }
        }

        public static void ResolveLnk(string lnk, out string target, out string args)
        {
            target = null; args = "";
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                Type st = sc.GetType();
                target = (string)st.InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null);
                args = (string)st.InvokeMember("Arguments", System.Reflection.BindingFlags.GetProperty, null, sc, null) ?? "";
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sc);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sh);
            }
            catch { }
        }

        /// <summary>登录或开机时运行的计划任务（不含 Microsoft 自带的）。</summary>
        static void ReadTasks(List<StartupItem> list)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks");
            if (!Directory.Exists(root)) return;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                string[] files, dirs;
                try { files = Directory.GetFiles(d); dirs = Directory.GetDirectories(d); } catch { continue; }
                foreach (string sd in dirs) stack.Push(sd);
                bool ms = Util.IsUnder(d, Path.Combine(root, "Microsoft"));
                foreach (string f in files)
                {
                    string xml;
                    try { xml = File.ReadAllText(f); } catch { continue; }
                    if (xml.IndexOf("<LogonTrigger", StringComparison.Ordinal) < 0 && xml.IndexOf("<BootTrigger", StringComparison.Ordinal) < 0) continue;
                    Match m = Regex.Match(xml, @"<Command>\s*(.*?)\s*</Command>", RegexOptions.Singleline);
                    if (!m.Success) continue;
                    string cmd = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
                    Match a = Regex.Match(xml, @"<Arguments>\s*(.*?)\s*</Arguments>", RegexOptions.Singleline);
                    string args = a.Success ? System.Net.WebUtility.HtmlDecode(a.Groups[1].Value.Trim()) : "";
                    Match s = Regex.Match(xml, @"<Settings>.*?<Enabled>\s*(true|false)\s*</Enabled>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                    string tp = f.Substring(root.Length).Replace('/', '\\');
                    var it = new StartupItem
                    {
                        Name = Path.GetFileName(f), TaskPath = tp, Source = StartSource.Task,
                        Command = (cmd.Contains(" ") && !cmd.StartsWith("\"") ? "\"" + cmd + "\"" : cmd) + (args.Length > 0 ? " " + args : ""),
                        Enabled = !(s.Success && s.Groups[1].Value.Equals("false", StringComparison.OrdinalIgnoreCase))
                    };
                    it.Exe = Util.Norm(cmd.Trim('"'));
                    if (ms)
                    {
                        // Microsoft 目录下只列伪装的：指向 Windows 以外、没有有效签名的程序
                        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                        if (it.Exe == null || !File.Exists(it.Exe) || Util.IsUnder(it.Exe, win) || Sys.IsSigned(it.Exe)) continue;
                        it.Hidden = true;
                    }
                    list.Add(it);
                }
            }
        }

        /// <summary>商店应用声明的启动任务（设置 → 应用 → 启动 里的那些）。State: 0 默认关, 1 用户关, 2 开, 3 策略关, 4 策略开。</summary>
        static void ReadStore(List<StartupItem> list, List<AppEntry> apps)
        {
            using (var root = Registry.CurrentUser.OpenSubKey(StoreRoot))
            {
                if (root == null) return;
                foreach (string fam in root.GetSubKeyNames())
                {
                    using (var fk = root.OpenSubKey(fam))
                    {
                        if (fk == null) continue;
                        foreach (string task in fk.GetSubKeyNames())
                        {
                            using (var tk = fk.OpenSubKey(task))
                            {
                                if (tk == null) continue;
                                object v = tk.GetValue("State");
                                if (!(v is int)) continue;
                                int st = (int)v;
                                AppEntry app = null;
                                if (apps != null)
                                    app = apps.FirstOrDefault(x => x.Kind == AppKind.Store && x.PackageFullName != null && FamilyOf(x.PackageFullName).Equals(fam, StringComparison.OrdinalIgnoreCase));
                                string nm = app != null ? app.Name : fam.Split('_')[0];
                                var it = new StartupItem
                                {
                                    Name = nm, Source = StartSource.Store, StoreKey = StoreRoot + "\\" + fam + "\\" + task, StoreState = st,
                                    Enabled = st == 2 || st == 4, Locked = st == 3 || st == 4, App = app, Command = "shell:AppsFolder  " + fam + "  (" + task + ")"
                                };
                                list.Add(it);
                            }
                        }
                    }
                }
            }
        }

        static string FamilyOf(string fullName)
        {
            string[] p = fullName.Split('_');
            return p.Length >= 5 ? p[0] + "_" + p[p.Length - 1] : fullName;
        }

        /// <summary>从命令行里找出真正被启动的程序（跳过 rundll32 / cmd / explorer 这类外壳）。</summary>
        public static string ExeOf(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return null;
            string c = Environment.ExpandEnvironmentVariables(cmd).Trim();
            string first, rest;
            if (c.StartsWith("\""))
            {
                int q = c.IndexOf('"', 1);
                if (q < 0) return null;
                first = c.Substring(1, q - 1);
                rest = c.Substring(q + 1).Trim();
            }
            else if (Regex.IsMatch(c, @"^[A-Za-z]:\\"))
            {
                if (!Util.SplitCommand(c, out first, out rest)) { first = c; rest = ""; }
            }
            else
            {
                int sp = c.IndexOf(' ');
                first = sp < 0 ? c : c.Substring(0, sp);
                rest = sp < 0 ? "" : c.Substring(sp + 1).Trim();
            }
            string n = Path.GetFileName(first).ToLowerInvariant();
            if (!n.EndsWith(".exe")) n += ".exe";
            if ((n == "rundll32.exe" || n == "cmd.exe" || n == "explorer.exe" || n == "wscript.exe" || n == "cscript.exe" || n == "conhost.exe" || n == "start.exe") && rest.Length > 0)
            {
                Match m = Regex.Match(rest, @"""?([A-Za-z]:\\[^""]+?\.(exe|dll|vbs|bat|cmd))", RegexOptions.IgnoreCase);
                if (m.Success) return Util.Norm(m.Groups[1].Value);
            }
            string full = Util.Norm(first);
            if (full == null && !first.Contains("\\"))
            {
                string sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), n);
                if (File.Exists(sys)) full = sys;
            }
            return full;
        }

        static AppEntry Match(string exe, List<AppEntry> apps)
        {
            if (exe == null || apps == null) return null;
            var a = apps.FirstOrDefault(x => x.MainExe != null && x.MainExe.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (a != null) return a;
            // 安装目录最深（最具体）的那个程序
            return apps.Where(x => x.Kind != AppKind.Store && x.InstallLocation != null && !x.LocationGuessed && Util.IsUnder(exe, x.InstallLocation))
                       .OrderByDescending(x => x.InstallLocation.Length).FirstOrDefault();
        }

        static void Describe(StartupItem it)
        {
            var a = it.App;
            if (a != null)
            {
                it.Function = a.FunctionText;
                it.Publisher = a.Publisher;
                if (it.Candidate) it.Name = a.Name;
            }
            if (it.Exe != null && File.Exists(it.Exe))
            {
                if (it.Function.Length == 0 || it.Publisher.Length == 0)
                    try
                    {
                        var vi = FileVersionInfo.GetVersionInfo(it.Exe);
                        if (it.Function.Length == 0) it.Function = (vi.FileDescription ?? "").Trim();
                        if (it.Publisher.Length == 0) it.Publisher = (vi.CompanyName ?? "").Trim();
                    }
                    catch { }
            }
            else if (!it.Candidate && it.Source != StartSource.Store && it.Exe != null)
                it.Missing = true;

            if (it.Candidate) { it.Advice = ""; return; }
            if (it.Missing) { it.Advice = L.T("程序已不存在，可以删除"); it.Keep = false; return; }
            string cat = a != null ? a.Category : "";
            if ((a != null && a.Importance == 0) || KeepCat.IsMatch(cat ?? "") || KeepName.IsMatch(it.Name + " " + it.Command + " " + it.Publisher))
            {
                it.Keep = true;
                it.Advice = L.T("建议保留：驱动、安全、输入或同步");
            }
            else if (it.AddedByUs) it.Advice = L.T("你在这里加的");
            else if (it.Locked) it.Advice = L.T("由系统策略控制，不能改");
            else it.Advice = a != null && a.Suspect != null ? L.T("可疑，建议卸载这个程序") : it.Hidden ? L.T("伪装成系统任务，建议关掉") : it.IsService ? (a != null ? L.F("卸载「{0}」时一起移除", a.Name) : it.Hidden ? L.T("在系统目录里但没有签名，请留意") : "") : it.Enabled ? L.T("可以关掉") : "";
        }

        // ------------------------------------------------------------------
        //  修改
        // ------------------------------------------------------------------

        static void WriteApproved(RegistryKey hive, string sub, string name, bool on)
        {
            using (var k = hive.CreateSubKey(Approved + sub))
            {
                var b = new byte[12];
                b[0] = (byte)(on ? 2 : 3);
                if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTimeUtc()).CopyTo(b, 4);
                k.SetValue(name, b, RegistryValueKind.Binary);
            }
        }

        /// <summary>启用 / 禁用一个已有的启动项。成功返回 null，失败返回原因。</summary>
        public static string SetEnabled(StartupItem it, bool on)
        {
            try
            {
                switch (it.Source)
                {
                    case StartSource.RunUser:
                        if (!on && it.AddedByUs) return RemoveAdded(it);
                        WriteApproved(Registry.CurrentUser, "Run", it.ValueName, on); break;
                    case StartSource.RunMachine: WriteApproved(Registry.LocalMachine, "Run", it.ValueName, on); break;
                    case StartSource.RunMachine32: WriteApproved(Registry.LocalMachine, "Run32", it.ValueName, on); break;
                    case StartSource.FolderUser: WriteApproved(Registry.CurrentUser, "StartupFolder", it.ValueName, on); break;
                    case StartSource.FolderCommon: WriteApproved(Registry.LocalMachine, "StartupFolder", it.ValueName, on); break;
                    case StartSource.Task:
                        {
                            int rc = Util.RunWait("schtasks.exe", "/Change /TN \"" + it.TaskPath + "\" " + (on ? "/ENABLE" : "/DISABLE"), true);
                            if (rc != 0) return L.F("计划任务修改失败（代码 {0}，可能需要管理员权限）。", rc);
                            break;
                        }
                    case StartSource.Store:
                        if (it.Locked) return L.T("这一项由系统策略控制，不能修改。");
                        using (var k = Registry.CurrentUser.OpenSubKey(it.StoreKey, true))
                        {
                            if (k == null) return L.T("找不到这个商店应用的启动任务。");
                            k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord);
                        }
                        it.StoreState = on ? 2 : 1;
                        break;
                    default: return L.T("不支持的启动项类型。");
                }
                it.Enabled = on;
                Describe(it);
                return null;
            }
            catch (UnauthorizedAccessException) { return L.T("没有权限修改（所有用户的启动项需要以管理员身份运行 GeekCleaner）。"); }
            catch (System.Security.SecurityException) { return L.T("没有权限修改（所有用户的启动项需要以管理员身份运行 GeekCleaner）。"); }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>把一个程序加入当前用户的开机启动（Run 键）。</summary>
        public static string Add(StartupItem c)
        {
            if (c.Exe == null || !File.Exists(c.Exe)) return L.T("找不到程序文件。");
            try
            {
                string name = Regex.Replace(c.Name, @"[\\/:*?""<>|]", " ").Trim();
                if (name.Length == 0) name = Path.GetFileNameWithoutExtension(c.Exe);
                using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    string baseName = name;
                    for (int i = 2; run.GetValue(name) != null; i++) name = baseName + " (" + i + ")";
                    run.SetValue(name, "\"" + c.Exe + "\"", RegistryValueKind.String);
                }
                using (var ours = Registry.CurrentUser.CreateSubKey(OursKey)) ours.SetValue(name, c.Exe);
                WriteApproved(Registry.CurrentUser, "Run", name, true);
                c.Candidate = false;
                c.Source = StartSource.RunUser;
                c.ValueName = name;
                c.Command = "\"" + c.Exe + "\"";
                c.AddedByUs = true;
                c.Enabled = true;
                Describe(c);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>删除 GeekCleaner 加入的启动项，它回到“其他程序”里。</summary>
        public static string RemoveAdded(StartupItem it)
        {
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (run != null) run.DeleteValue(it.ValueName, false);
                using (var ours = Registry.CurrentUser.OpenSubKey(OursKey, true)) if (ours != null) ours.DeleteValue(it.ValueName, false);
                using (var ap = Registry.CurrentUser.OpenSubKey(Approved + "Run", true)) if (ap != null) ap.DeleteValue(it.ValueName, false);
                it.Candidate = true;
                it.AddedByUs = false;
                it.Enabled = false;
                it.Source = StartSource.None;
                it.ValueName = null;
                Describe(it);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>删除失效的启动项（目标程序已不存在）。先放进隔离区，可以恢复。</summary>
        public static string DeleteMissing(StartupItem it)
        {
            if (!it.Missing) return L.T("只能删除已失效的启动项；正常的请用取消勾选来禁用。");
            try
            {
                switch (it.Source)
                {
                    case StartSource.RunUser:
                    case StartSource.RunMachine:
                    case StartSource.RunMachine32:
                        {
                            var v = new LeftoverItem { Kind = LeftKind.RegValue, Hive = it.Source == StartSource.RunUser ? "HKCU" : "HKLM", ValueName = it.ValueName,
                                KeyPath = "SOFTWARE" + (it.Source == StartSource.RunMachine32 ? Run32Key : RunKey).Substring(8) };
                            var d = Remover.Delete(new List<LeftoverItem> { v }, L.F("启动项 {0}", it.Name), null, System.Threading.CancellationToken.None);
                            return d.Reasons.Count > 0 ? d.Reasons.Values.First() : null;
                        }
                    case StartSource.FolderUser:
                    case StartSource.FolderCommon:
                        if (it.LnkPath != null && File.Exists(it.LnkPath))
                        {
                            var q = Quarantine.Begin(L.F("启动项 {0}", it.Name));
                            if (!q.Move(it.LnkPath, 0)) return L.T("无法移走快捷方式。");
                            q.Finish(null);
                        }
                        return null;
                    case StartSource.Task:
                        {
                            var r = Remover.Delete(new List<LeftoverItem> { new LeftoverItem { Kind = LeftKind.Task, FsPath = it.TaskPath } }, L.F("启动项 {0}", it.Name), null, System.Threading.CancellationToken.None);
                            return r.Reasons.Count > 0 ? r.Reasons.Values.First() : null;
                        }
                    default: return L.T("这种启动项请在对应的程序或任务计划程序里删除。");
                }
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
