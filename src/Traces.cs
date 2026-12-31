using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace GeekCleaner
{
    /// <summary>
    /// 顺藤摸瓜：从用户选中的程序出发，找出它藏在别处的文件（自启动、服务、驱动、任务、正在运行的进程指向的文件）。
    /// 每个候选按证据打分；证据够强才算“属于它”，差一点的只列出来、默认不勾选，再弱的不显示。
    /// 必须在运行程序自带的卸载程序之前执行：卸载后主程序不在了，很多证据就没了。
    /// </summary>
    class Tracer
    {
        public readonly AppEntry App;
        public bool MainSure;                                        // 主目录可信（登记的，或推断后得到印证）
        public readonly List<string> Owned = new List<string>();     // 属于它的文件夹 / 文件（含主目录）
        public readonly Dictionary<string, string> Why = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Weak = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> ExeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public string ProxyOwner;                                    // 占用本机代理端口的程序（属于它时才有值）
        public string Company = "";

        const int MaxHidden = 8;
        readonly string main;
        readonly List<string> words;                                 // 折叠后的名称关键词（英文 ≥5、中文 ≥2）
        readonly List<string> initials = new List<string>();
        readonly List<DateTime> born = new List<DateTime>();         // 程序的安装时刻
        readonly List<string> blobs = new List<string>();            // 程序文件内容（按单字节读入，只用来找路径文字）
        List<Sys.Proc> procs = new List<Sys.Proc>();
        readonly string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        static readonly HashSet<string> BigVendors = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "microsoftcorporation", "microsoft", "googlellc", "googleinc", "nvidiacorporation", "intelcorporation", "advancedmicrodevicesinc", "realteksemiconductorcorp"
        };

        public Tracer(AppEntry a, string mainDir, IEnumerable<string> terms)
        {
            App = a;
            main = mainDir;
            words = terms.Select(Sys.Fold).Where(t => t.Length >= (t.Any(c => c >= 0x2E80) ? 2 : 5)).Distinct().ToList();
            foreach (string t in terms)
            {
                // SpeedClean → sc：流氓软件常用缩写给隐藏组件起名
                string caps = new string(Regex.Replace(t, @"[^A-Za-z ]", "").Split(' ').SelectMany(w => w.Where((c, i) => char.IsUpper(c) || i == 0)).ToArray());
                if (caps.Length >= 2 && caps.Length <= 5 && caps.Length < t.Length) initials.Add(caps.ToLowerInvariant());
            }
        }

        /// <summary>文字里是否出现程序名（用于网址、hosts 注释、证书名这类字段）。</summary>
        public bool HasWord(string s)
        {
            string f = Sys.Fold(s);
            return f.Length > 0 && words.Any(w => f.Contains(w));
        }

        public void Build(Action<string> progress, CancellationToken ct)
        {
            Owned.Clear(); Why.Clear(); Weak.Clear();
            if (main == null || !Directory.Exists(main)) return;
            if (progress != null) progress(L.T("正在查找隐藏组件…"));

            string exe = MainExe();
            if (exe != null) Company = Sys.Company(exe);
            MainSure = !App.LocationGuessed || Corroborated(exe);
            if (!MainSure) return;
            Owned.Add(main);

            try { born.Add(Directory.GetCreationTime(main)); } catch { }
            if (exe != null) try { born.Add(File.GetCreationTime(exe)); } catch { }
            LoadBlobs(ct);
            procs = Sys.Processes();
            int port = Sys.LocalProxyPort();

            var cand = Sys.AutoTargets(ct);
            foreach (var p in procs) if (p.Path != null) Sys.Put(cand, p.Path, L.T("正在运行"));
            // 找到一个隐藏组件后，它又可能牵出别的，所以最多追三轮
            for (int round = 0; round < 3; round++)
            {
                bool more = false;
                foreach (var kv in cand)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Has(kv.Key)) continue;
                    string why;
                    int need, s = Score(kv.Key, out why, out need);
                    if (s >= need)
                    {
                        string unit = Unit(kv.Key);
                        if (!Owned.Contains(unit, StringComparer.OrdinalIgnoreCase)) { Owned.Add(unit); Why[unit] = L.F("{0}；{1}", kv.Value, why); more = true; }
                    }
                    else if (s > 0 && s == need - 1) Weak[kv.Key] = L.F("{0}；{1}", kv.Value, why);
                }
                if (!more) break;
            }
            // 保险：一个程序不会有这么多散落的隐藏组件，超出说明判断失准，全部降为“请确认”
            if (Owned.Count > 1 + MaxHidden)
            {
                foreach (string o in Owned.Skip(1).ToList()) { Weak[o] = Why[o]; Why.Remove(o); Owned.Remove(o); }
            }
            foreach (string k in Weak.Keys.ToList()) if (Has(k)) Weak.Remove(k);

            foreach (string o in Owned)
            {
                if (File.Exists(o)) { if (o.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ExeNames.Add(Path.GetFileName(o)); continue; }
                try { foreach (string f in Directory.GetFiles(o, "*.exe")) ExeNames.Add(Path.GetFileName(f)); } catch { }
            }
            if (port > 0)
            {
                int pid = Sys.ListenerPid(port);
                var lp = procs.FirstOrDefault(x => x.Id == pid && x.Path != null);
                if (lp != null && Has(lp.Path)) ProxyOwner = lp.Path;
            }
            blobs.Clear();
        }

        /// <summary>路径属于这个程序（在它的某个文件夹里，或就是它的文件）。</summary>
        public bool Has(string path)
        {
            foreach (string o in Owned) if (Util.IsUnder(path, o)) return true;
            return false;
        }

        /// <summary>一段文字（注册表值、命令行、任务内容）是否引用了它的文件。返回命中的位置。</summary>
        public string Mentions(string text)
        {
            foreach (string o in Owned) if (Util.ContainsPath(text, o)) return o;
            return null;
        }

        string MainExe()
        {
            var c = new List<string>();
            if (App.MainExe != null) c.Add(App.MainExe);
            if (App.DisplayIcon != null) c.Add(Regex.Replace(App.DisplayIcon.Trim().Trim('"'), @",\s*-?\d+$", ""));
            foreach (string s in c)
            {
                string f = Util.Norm(s);
                if (f != null && f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Util.IsUnder(f, main) && File.Exists(f)) return f;
            }
            try { return Directory.GetFiles(main, "*.exe").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault(); } catch { return null; }
        }

        /// <summary>推断出的主目录要有独立证据才可信：目录名与程序相像、主程序的开发公司与登记的发布者一致、里面没有别的程序。</summary>
        bool Corroborated(string exe)
        {
            if (exe == null || Company.Length == 0) return false;
            string why;
            return Guard.NameLike(main, App) && Sys.SameCompany(Company, App.Publisher) && Guard.CheckWholeDir(main, App, out why) == 0;
        }

        void LoadBlobs(CancellationToken ct)
        {
            Encoding latin = Encoding.GetEncoding(28591);
            long total = 0;
            try
            {
                foreach (string f in Directory.GetFiles(main).Where(x => Regex.IsMatch(x, @"\.(exe|dll|ini|json|xml|cfg|dat)$", RegexOptions.IgnoreCase))
                                              .OrderBy(x => new FileInfo(x).Length))
                {
                    ct.ThrowIfCancellationRequested();
                    long len = new FileInfo(f).Length;
                    if (len > 16 << 20 || total + len > 32 << 20) break;
                    total += len;
                    try { blobs.Add(Squash(latin.GetString(File.ReadAllBytes(f)))); } catch { }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        /// <summary>去掉零字节并转小写：双字节的英文路径和单字节的写法就变成同一种，只需找一次。</summary>
        static string Squash(string latin) { return latin.Replace("\0", "").ToLowerInvariant(); }

        static bool InBlobs(List<string> data, string needle)
        {
            string n = Squash(Encoding.GetEncoding(28591).GetString(needle.All(c => c < 0x80) ? Encoding.ASCII.GetBytes(needle) : Encoding.Unicode.GetBytes(needle)));
            foreach (string b in data) if (b.IndexOf(n, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        int Score(string path, out string why, out int need)
        {
            var r = new List<string>();
            int s = 0;
            bool inWin = Util.IsUnder(path, win);
            need = 3;
            why = "";
            if (!File.Exists(path)) return 0;
            foreach (var o in Guard.KnownApps)
                if (o != App && o.InstallLocation != null && Util.IsUnder(path, o.InstallLocation)) return 0; // 别的程序自己的文件
            if (Util.IsUnder(path, AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'))) return 0;
            if (path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) return 0;               // 商店应用由系统管理

            if (inWin && Sys.IsSigned(path)) return 0;      // Windows 目录里有签名的文件一律不碰

            string name = Path.GetFileName(path), stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            string dirName = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            bool named = HasWord(name) || (!inWin && HasWord(dirName));
            if (named) { s++; r.Add(L.T("名称与它一致")); }
            bool refd = InBlobs(blobs, dirName + "\\" + name) || (inWin && name.Length >= 8 && InBlobs(blobs, name));
            // “bin\python.exe” 这种到处都有的位置，程序里提到它不算有力证据
            if (refd) { s += LeftoverScanner.IsGeneric(dirName) ? 1 : 2; r.Add(L.T("它的程序文件里写着这个位置")); }
            if (Company.Length > 0 && !BigVendors.Contains(Sys.Fold(Company)) && Sys.SameCompany(Company, Sys.Company(path))) { s++; r.Add(L.T("同一家公司")); }
            if (s == 0 && !inWin) return 0;   // 只有时间、缩写相近，或只是被它启动过，都不足以怀疑
            if (StartedByIt(path)) { s++; r.Add(L.T("由它启动")); }
            DateTime t = DateTime.MinValue;
            try { t = File.GetCreationTime(path); } catch { }
            if (born.Any(b => Math.Abs((b - t).TotalMinutes) <= 3)) { s++; r.Add(L.T("与它同时装入")); }
            if (initials.Any(i => stem.StartsWith(i))) { s++; r.Add(L.T("名称是它的缩写")); }
            if (inWin)
            {
                if (s == 0) return 0;
                s++; r.Add(L.T("系统目录里没有签名的文件"));
            }
            // 同公司的其他软件也在用的公共组件：只提示，不默认清除
            foreach (var o in Guard.KnownApps)
            {
                if (s < need || o == App || o.InstallLocation == null || o.LocationGuessed || !Sys.SameCompany(o.Publisher, App.Publisher)) continue;
                if (UsedBy(o, dirName + "\\" + name)) { s = need - 1; r.Add(L.F("「{0}」也在用", o.Name)); }
            }
            why = string.Join(L.T("、"), r);
            return s;
        }

        static bool UsedBy(AppEntry o, string tail)
        {
            var data = new List<string>();
            try
            {
                foreach (string f in Directory.GetFiles(o.InstallLocation, "*.exe").Take(6))
                    if (new FileInfo(f).Length <= 16 << 20) data.Add(Squash(Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(f))));
            }
            catch { }
            return InBlobs(data, tail);
        }

        /// <summary>
        /// 进程是不是由它的程序启动的。只看“它启动了谁”，绝不反过来看“谁启动了它”：
        /// 启动它的往往是资源管理器、终端、编辑器，沿着往上追会把整台电脑正在运行的程序都算进来。
        /// </summary>
        bool StartedByIt(string path)
        {
            foreach (var p in procs)
                if (p.Path != null && string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase))
                    foreach (var q in procs) if (q.Id == p.Parent && q.Path != null && Has(q.Path)) return true;
            return false;
        }

        /// <summary>隐藏组件的清除单位：在 AppData / ProgramData / Program Files 下独占一个文件夹时取整个文件夹，否则只取这个文件。</summary>
        string Unit(string file)
        {
            string d = Path.GetDirectoryName(file), why;
            if (d == null || !Util.IsSafePath(d)) return file;
            Environment.SpecialFolder[] ok = {
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86
            };
            if (!ok.Any(f => Util.IsUnder(d, Environment.GetFolderPath(f)))) return file;
            if (Guard.CheckWholeDir(d, App, out why) != 0) return file;
            try
            {
                // 文件夹里混着别家公司的程序时，只动这一个文件
                foreach (string e in Directory.GetFiles(d, "*.exe").Take(50))
                {
                    string c = Sys.Company(e);
                    if (c.Length > 0 && !Sys.SameCompany(c, Company) && !Sys.SameCompany(c, App.Publisher)) return file;
                }
                for (string up = Path.GetDirectoryName(d); up != null && Util.IsSafePath(up); up = Path.GetDirectoryName(up))
                {
                    if (Directory.GetFileSystemEntries(up).Length != 1 || Guard.CheckWholeDir(up, App, out why) != 0) break;
                    d = up;
                }
            }
            catch { return file; }
            return d;
        }
    }

    /// <summary>读取系统状态的小工具：进程、签名、自启动位置、代理、快捷方式、证书、WMI。这里的读取都不修改系统；修改函数单独标明。</summary>
    static class Sys
    {
        public class Proc { public int Id, Parent; public string Path; }

        public static string Fold(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        public static bool SameCompany(string a, string b)
        {
            string x = Fold(a), y = Fold(b);
            if (x.Length < 4 || y.Length < 4) return x.Length > 0 && x == y;
            return x == y || x.StartsWith(y) || y.StartsWith(x);
        }

        public static string Company(string file)
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(file);
                return (vi.CompanyName ?? "").Trim();
            }
            catch { return ""; }
        }

        public static void Put(Dictionary<string, string> d, string path, string src)
        {
            string old;
            if (!d.TryGetValue(path, out old)) d[path] = src;
            else if (!old.Contains(src)) d[path] = L.F("{0}、{1}", old, src);
        }

        // ---------------- 进程 ----------------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] static extern bool Process32First(IntPtr h, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] static extern bool Process32Next(IntPtr h, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        public static List<Proc> Processes()
        {
            var l = new List<Proc>();
            IntPtr h = CreateToolhelp32Snapshot(2, 0);
            if (h == new IntPtr(-1)) return l;
            try
            {
                var e = new PROCESSENTRY32();
                e.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (!Process32First(h, ref e)) return l;
                do
                {
                    if (e.th32ProcessID > 4)
                        l.Add(new Proc { Id = (int)e.th32ProcessID, Parent = (int)e.th32ParentProcessID, Path = Force.PathOfPid((int)e.th32ProcessID) });
                } while (Process32Next(h, ref e));
            }
            finally { CloseHandle(h); }
            return l;
        }

        // ---------------- 注册表快速读取 ----------------

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegEnumValueW")]
        static extern int RegEnumValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle h, int i, char[] name, ref int cch, IntPtr r, out int type, byte[] data, ref int cb);
        [ThreadStatic] static char[] nameBuf;
        [ThreadStatic] static byte[] dataBuf;

        /// <summary>
        /// 枚举一个注册表项里“可能含路径”的值（名称或内容带冒号）。一次系统调用同时取名称和内容，
        /// 不含冒号的直接跳过，比逐个 GetValue 快得多。allNames 为 true 时不按名称过滤。
        /// </summary>
        public static void EachPathValue(RegistryKey key, bool allNames, Action<string, string> f)
        {
            if (nameBuf == null) { nameBuf = new char[16384]; dataBuf = new byte[65536]; }
            var h = key.Handle;
            for (int i = 0; ; i++)
            {
                int cch = nameBuf.Length, cb = dataBuf.Length, type;
                int rc = RegEnumValue(h, i, nameBuf, ref cch, IntPtr.Zero, out type, dataBuf, ref cb);
                if (rc == 234) { dataBuf = new byte[Math.Max(cb, dataBuf.Length * 2)]; if (dataBuf.Length > 64 << 20) { dataBuf = new byte[65536]; continue; } i--; continue; }
                if (rc != 0) return;   // 259 = 没有更多了
                bool nameHit = allNames || Array.IndexOf(nameBuf, ':', 0, cch) >= 0;
                string v = null;
                if (type == 1 || type == 2 || type == 7)
                    for (int k = 0; k + 1 < cb; k += 2)
                        if (dataBuf[k] == 0x3A && dataBuf[k + 1] == 0) { v = Encoding.Unicode.GetString(dataBuf, 0, cb & ~1); break; }
                if (nameHit || v != null) f(new string(nameBuf, 0, cch), v);
            }
        }

        // ---------------- 签名 ----------------

        [DllImport("wintrust.dll")] static extern bool CryptCATAdminAcquireContext(out IntPtr admin, IntPtr subsystem, uint flags);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminCalcHashFromFileHandle(IntPtr file, ref uint cb, byte[] hash, uint flags);
        [DllImport("wintrust.dll")] static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, uint cb, uint flags, IntPtr prev);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr cat, uint flags);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

        /// <summary>文件自带签名，或登记在系统安全目录里（Windows 自带文件多数是后者）。读不了时按“有签名”处理，宁可不动。</summary>
        public static bool IsSigned(string file)
        {
            bool r;
            lock (signed) if (signed.TryGetValue(file, out r)) return r;
            r = ReadSigned(file);
            lock (signed) signed[file] = r;
            return r;
        }

        static readonly Dictionary<string, bool> signed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        static bool ReadSigned(string file)
        {
            try { X509Certificate.CreateFromSignedFile(file); return true; } catch { }
            IntPtr admin = IntPtr.Zero;
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (!CryptCATAdminAcquireContext(out admin, IntPtr.Zero, 0)) return true;
                    uint cb = 64;
                    var hash = new byte[64];
                    if (!CryptCATAdminCalcHashFromFileHandle(fs.SafeFileHandle.DangerousGetHandle(), ref cb, hash, 0)) return true;
                    IntPtr cat = CryptCATAdminEnumCatalogFromHash(admin, hash, cb, 0, IntPtr.Zero);
                    if (cat == IntPtr.Zero) return false;
                    CryptCATAdminReleaseCatalogContext(admin, cat, 0);
                    return true;
                }
            }
            catch { return true; }
            finally { if (admin != IntPtr.Zero) CryptCATAdminReleaseContext(admin, 0); }
        }

        // ---------------- 自启动位置 ----------------

        static readonly Regex FileRx = new Regex(@"(?:[A-Za-z]:\\|%[A-Za-z()0-9]+%\\|\\SystemRoot\\|(?<![\w\\])system32\\)[^""<>|*?\r\n\0]*?\.(?:exe|dll|sys|ocx|bat|cmd|vbs|js|ps1)(?![\w.])", RegexOptions.IgnoreCase);

        /// <summary>取出一段命令行里出现的全部程序文件（含 rundll32、cmd 的参数），规范成完整路径。</summary>
        public static List<string> FilesIn(string cmd)
        {
            var l = new List<string>();
            if (string.IsNullOrEmpty(cmd)) return l;
            foreach (Match m in FileRx.Matches(cmd.Replace(@"\??\", "")))
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), p = m.Value;
                if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = win + p.Substring(11);
                else if (p.StartsWith("system32", StringComparison.OrdinalIgnoreCase)) p = win + "\\" + p;
                p = Util.Norm(p);
                if (p != null) l.Add(p);
            }
            return l;
        }

        static void AddFrom(Dictionary<string, string> d, string cmd, string src)
        {
            foreach (string f in FilesIn(cmd)) Put(d, f, src);
        }

        public static string TaskRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks"); } }

        /// <summary>全部计划任务的文件（含 Microsoft 目录：伪装任务常藏在那里）。</summary>
        public static IEnumerable<string> TaskFiles()
        {
            var stack = new Stack<string>();
            if (Directory.Exists(TaskRoot)) stack.Push(TaskRoot);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                string[] files = new string[0];
                try { foreach (string s in Directory.GetDirectories(d)) stack.Push(s); files = Directory.GetFiles(d); } catch { }
                foreach (string f in files) yield return f;
            }
        }

        /// <summary>服务的真正程序：svchost 承载的服务看 ServiceDll，否则看 ImagePath。</summary>
        public static string ServiceCommand(RegistryKey svc)
        {
            const RegistryValueOptions raw = RegistryValueOptions.DoNotExpandEnvironmentNames;
            string img = svc.GetValue("ImagePath", null, raw) as string ?? "";
            string dll = svc.GetValue("ServiceDll", null, raw) as string;
            if (dll == null)
                using (var p = svc.OpenSubKey("Parameters")) if (p != null) dll = p.GetValue("ServiceDll", null, raw) as string;
            return dll == null ? img : img + " | " + dll;
        }

        static readonly object autoLock = new object();
        static Dictionary<string, string> autoCache;
        static int autoTick;

        /// <summary>所有自启动位置指向的文件 → 来源。批量卸载时一分钟内重复使用同一份结果。</summary>
        public static Dictionary<string, string> AutoTargets(CancellationToken ct)
        {
            lock (autoLock)
            {
                if (autoCache == null || unchecked(Environment.TickCount - autoTick) > 60000) { autoCache = ReadAuto(ct); autoTick = Environment.TickCount; }
                return new Dictionary<string, string>(autoCache, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>重新读取自启动位置（清除或恢复之后，旧结果已经过时）。</summary>
        public static void ForgetAuto() { lock (autoLock) autoCache = null; }

        static Dictionary<string, string> ReadAuto(CancellationToken ct)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            const string cv = @"Microsoft\Windows\CurrentVersion\", nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\";
            foreach (string hive in new[] { "HKCU", "HKLM" })
                using (var bk = LeftoverScanner.OpenHive(hive))
                {
                    foreach (string p in new[] { "SOFTWARE\\", "SOFTWARE\\WOW6432Node\\" })
                        foreach (string r in new[] { "Run", "RunOnce", @"Policies\Explorer\Run" })
                            Values(bk, p + cv + r, null, d, L.T("登录时启动"));
                    Values(bk, nt + "Winlogon", new[] { "Shell", "Userinit", "Taskman" }, d, L.T("登录时启动"));
                    Values(bk, nt + "Windows", new[] { "AppInit_DLLs", "Load", "Run" }, d, L.T("注入其他程序"));
                    foreach (string x in new[] { "Image File Execution Options", "SilentProcessExit" })
                        Subs(bk, nt + x, k => (k.GetValue("Debugger") as string ?? "") + " " + (k.GetValue("MonitorProcess") as string ?? "") + " " + (k.GetValue("VerifierDlls") as string ?? ""), d, L.T("劫持其他程序启动"), ct);
                    if (hive == "HKLM") Subs(bk, @"SYSTEM\CurrentControlSet\Services", ServiceCommand, d, L.T("系统服务"), ct);
                }
            foreach (string f in TaskFiles())
            {
                ct.ThrowIfCancellationRequested();
                try { if (new FileInfo(f).Length < 1024 * 1024) AddFrom(d, File.ReadAllText(f), L.T("计划任务")); } catch { }
            }
            foreach (var w in WmiConsumers()) AddFrom(d, w.Command, L.T("WMI 自启动"));
            return d;
        }

        static void Values(RegistryKey bk, string path, string[] only, Dictionary<string, string> d, string src)
        {
            try
            {
                using (var k = bk.OpenSubKey(path))
                    if (k != null)
                        foreach (string n in only ?? k.GetValueNames()) AddFrom(d, k.GetValue(n) as string, src);
            }
            catch { }
        }

        static void Subs(RegistryKey bk, string path, Func<RegistryKey, string> read, Dictionary<string, string> d, string src, CancellationToken ct)
        {
            try
            {
                using (var k = bk.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string s in k.GetSubKeyNames())
                    {
                        ct.ThrowIfCancellationRequested();
                        try { using (var c = k.OpenSubKey(s)) if (c != null) AddFrom(d, read(c), src); } catch { }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        // ---------------- 代理 ----------------

        public const string InetKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings";

        /// <summary>系统代理指向本机时返回端口，否则 0。</summary>
        public static int LocalProxyPort()
        {
            try
            {
                using (var bk = LeftoverScanner.OpenHive("HKCU"))
                using (var k = bk.OpenSubKey(InetKey))
                {
                    if (k == null || !(k.GetValue("ProxyEnable") is int) || (int)k.GetValue("ProxyEnable") == 0) return 0;
                    Match m = Regex.Match(k.GetValue("ProxyServer") as string ?? "", @"(?:127\.0\.0\.1|localhost):(\d+)", RegexOptions.IgnoreCase);
                    return m.Success ? int.Parse(m.Groups[1].Value) : 0;
                }
            }
            catch { return 0; }
        }

        [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int cls, int reserved);

        /// <summary>正在监听本机某端口的进程编号，没有返回 0。</summary>
        public static int ListenerPid(int port)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3 /* OWNER_PID_LISTENER */, 0);
            if (size <= 0) return 0;
            size += 4096;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, 2, 3, 0) != 0) return 0;
                int n = Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    int row = 4 + i * 24;
                    int p = Marshal.ReadInt32(buf, row + 8);
                    if ((((p & 0xFF) << 8) | ((p >> 8) & 0xFF)) == port) return Marshal.ReadInt32(buf, row + 20);
                }
                return 0;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        [DllImport("wininet.dll")] static extern bool InternetSetOption(IntPtr h, int opt, IntPtr buf, int len);

        /// <summary>【修改】通知系统重新读取代理设置。</summary>
        public static void RefreshProxy()
        {
            InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0);
        }

        // ---------------- 快捷方式 ----------------

        static object Com(object o, string name, System.Reflection.BindingFlags f, params object[] a)
        {
            return o.GetType().InvokeMember(name, f, null, o, a);
        }

        /// <summary>【修改】清空快捷方式目标后面的参数（浏览器快捷方式被塞进的网址）。</summary>
        public static void ClearLinkArgs(string lnk)
        {
            object sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object sc = Com(sh, "CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, lnk);
            Com(sc, "Arguments", System.Reflection.BindingFlags.SetProperty, "");
            Com(sc, "Save", System.Reflection.BindingFlags.InvokeMethod);
        }

        // ---------------- 根证书 ----------------

        public class Cert { public string Store, Thumb, Subject; public byte[] Raw; }

        public static List<Cert> RootCerts()
        {
            var l = new List<Cert>();
            foreach (var loc in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                try
                {
                    var st = new X509Store(StoreName.Root, loc);
                    st.Open(OpenFlags.ReadOnly);
                    try { foreach (X509Certificate2 c in st.Certificates) l.Add(new Cert { Store = loc.ToString(), Thumb = c.Thumbprint, Subject = c.Subject, Raw = c.RawData }); }
                    finally { st.Close(); }
                }
                catch { }
            }
            return l.GroupBy(c => c.Thumb).Select(g => g.OrderByDescending(c => c.Store == "LocalMachine").First()).ToList();
        }

        /// <summary>【修改】移除或加回一张根证书。</summary>
        public static void SetCert(string store, byte[] raw, bool add)
        {
            var st = new X509Store(StoreName.Root, (StoreLocation)Enum.Parse(typeof(StoreLocation), store));
            st.Open(OpenFlags.ReadWrite);
            try { var c = new X509Certificate2(raw); if (add) st.Add(c); else st.Remove(c); }
            finally { st.Close(); }
        }

        // ---------------- WMI 自启动 ----------------

        public class Wmi { public string Name, Path, Command; }

        public static List<Wmi> WmiConsumers()
        {
            var l = new List<Wmi>();
            foreach (string cls in new[] { "CommandLineEventConsumer", "ActiveScriptEventConsumer" })
            {
                try
                {
                    using (var s = new ManagementObjectSearcher(@"root\subscription", "SELECT * FROM " + cls))
                    {
                        s.Options.Timeout = TimeSpan.FromSeconds(5);
                        foreach (ManagementObject o in s.Get())
                            l.Add(new Wmi
                            {
                                Name = o["Name"] as string, Path = o.Path.RelativePath,
                                Command = cls[0] == 'C' ? (o["ExecutablePath"] as string ?? "") + " " + (o["CommandLineTemplate"] as string ?? "")
                                                        : (o["ScriptFileName"] as string ?? "") + " " + (o["ScriptText"] as string ?? "")
                            });
                    }
                }
                catch { }
            }
            return l;
        }

        static List<ManagementObject> WmiFamily(string path)
        {
            // 消费者 + 指向它的绑定 + 只被它使用的筛选器
            var l = new List<ManagementObject>();
            var filters = new List<string>();
            using (var s = new ManagementObjectSearcher(@"root\subscription", "SELECT * FROM __FilterToConsumerBinding"))
            {
                var all = s.Get().Cast<ManagementObject>().ToList();
                Func<string, string> rel = x => x.Substring(x.LastIndexOf(':') + 1);
                foreach (var b in all) if (rel((string)b["Consumer"]) == path) { l.Add(b); filters.Add(rel((string)b["Filter"])); }
                foreach (string f in filters.Distinct().ToList())
                    if (!all.Any(b => rel((string)b["Filter"]) == f && rel((string)b["Consumer"]) != path)) l.Add(new ManagementObject(@"root\subscription", f, null));
            }
            l.Add(new ManagementObject(@"root\subscription", path, null));
            return l;
        }

        /// <summary>导出成 MOF 文本，可用 mofcomp 恢复。</summary>
        public static string WmiExport(string path)
        {
            var sb = new StringBuilder("#pragma namespace(\"\\\\\\\\.\\\\root\\\\subscription\")\r\n");
            foreach (var o in Enumerable.Reverse(WmiFamily(path))) { o.Get(); sb.Append(o.GetText(TextFormat.Mof)).Append("\r\n"); }
            return sb.ToString();
        }

        /// <summary>【修改】删除一个 WMI 自启动项。</summary>
        public static void WmiDelete(string path)
        {
            foreach (var o in WmiFamily(path)) o.Delete();
        }

        // ---------------- 其他 ----------------

        public static string HostsPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts"); } }

        /// <summary>电脑由公司或学校统一管理（加入域）：浏览器策略可能是管理员设的。</summary>
        public static bool Managed()
        {
            try
            {
                using (var bk = LeftoverScanner.OpenHive("HKLM"))
                using (var k = bk.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters"))
                    return k != null && (k.GetValue("Domain") as string ?? "").Length > 0;
            }
            catch { return true; }
        }

        public static DateTime BootTime()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem"))
                    foreach (ManagementObject o in s.Get()) return ManagementDateTimeConverter.ToDateTime((string)o["LastBootUpTime"]);
            }
            catch { }
            return DateTime.MinValue;
        }
    }
}
