using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GeekCleaner
{
    /// <summary>读取这台电脑的配置和常用设置。只读，不联网。</summary>
    class PcInfo
    {
        public string Os = "", Cpu = "", Memory = "", Gpu = "", Browser = "", Proxy = L.T("未开启"), Downloads = "", Sleep = "", Antivirus = "", Sense = "";
        public List<string[]> Disks = new List<string[]>();     // { 名称, 类型和健康状态, "1" 表示有问题 }
        public int StartCount = -1;
        public bool ProxyLocal, ProxyDead, NoAntivirus;

        static IEnumerable<ManagementObject> Query(string scope, string q)
        {
            var l = new List<ManagementObject>();
            try
            {
                using (var s = new ManagementObjectSearcher(scope, q))
                    foreach (ManagementObject o in s.Get()) l.Add(o);
            }
            catch { }
            return l;
        }

        static string Str(ManagementObject o, string n) { try { return (Convert.ToString(o[n]) ?? "").Trim(); } catch { return ""; } }
        static long Num(ManagementObject o, string n) { try { return Convert.ToInt64(o[n]); } catch { return 0; } }

        static object Reg(string hive, string path, string name)
        {
            try { using (var b = LeftoverScanner.OpenHive(hive)) using (var k = b.OpenSubKey(path)) return k == null ? null : k.GetValue(name); }
            catch { return null; }
        }

        public static PcInfo Read(List<AppEntry> apps)
        {
            var p = new PcInfo();
            Parallel.Invoke(
                () => Safe(() => p.System()), () => Safe(() => p.Storage()), () => Safe(() => p.Settings()),
                () => Safe(() => { p.StartCount = StartupManager.Scan(apps).Count(i => !i.Candidate && !i.IsService && i.Enabled && !i.Missing); }));
            return p;
        }

        static void Safe(Action a) { try { a(); } catch { } }

        void System()
        {
            const string cv = @"root\cimv2";
            foreach (var o in Query(cv, "SELECT Caption, BuildNumber FROM Win32_OperatingSystem"))
            {
                string ver = Reg("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion") as string;
                Os = Str(o, "Caption").Replace("Microsoft ", "") + (string.IsNullOrEmpty(ver) ? "" : " " + ver);
            }
            foreach (var o in Query(cv, "SELECT Name, NumberOfCores FROM Win32_Processor"))
                Cpu = L.F("{0}，{1} 核", Regex.Replace(Regex.Replace(Str(o, "Name"), @"\((R|TM)\)|\bCPU\b|Processor|\d+-Core|with Radeon.*|@.*$", " "), @"\s+", " ").Trim(), Num(o, "NumberOfCores"));
            long mem = 0, speed = 0;
            foreach (var o in Query(cv, "SELECT Capacity, ConfiguredClockSpeed FROM Win32_PhysicalMemory")) { mem += Num(o, "Capacity"); speed = Math.Max(speed, Num(o, "ConfiguredClockSpeed")); }
            if (mem > 0) Memory = (mem >> 30) + " GB" + (speed > 0 ? L.F("，{0} MHz", speed) : "");
            var gpus = new List<string>();
            foreach (var o in Query(cv, "SELECT Name, PNPDeviceID FROM Win32_VideoController"))
            {
                string n = Str(o, "Name");
                if (!Str(o, "PNPDeviceID").StartsWith("PCI", StringComparison.OrdinalIgnoreCase) || gpus.Any(x => x.StartsWith(n))) continue;
                gpus.Add(n + VideoMemory(n));
            }
            Gpu = string.Join(L.T("；"), gpus.OrderByDescending(x => x.Contains("GB")).ToArray());
        }

        // Win32_VideoController 的显存字段最多只能表示 4 GB，所以从驱动登记的信息里读
        static string VideoMemory(string name)
        {
            const string cls = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\";
            for (int i = 0; i < 12; i++)
            {
                string k = cls + i.ToString("0000");
                if (!string.Equals(Reg("HKLM", k, "DriverDesc") as string, name, StringComparison.OrdinalIgnoreCase)) continue;
                object v = Reg("HKLM", k, "HardwareInformation.qwMemorySize");
                if (v is long && (long)v >= (1L << 30)) return L.F("，{0} GB", Math.Round((long)v / 1073741824.0));
            }
            return "";
        }

        void Storage()
        {
            foreach (var o in Query(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk"))
            {
                long media = Num(o, "MediaType"), bus = Num(o, "BusType"), health = Num(o, "HealthStatus");
                string type = bus == 17 ? L.T("NVMe 固态") : media == 4 ? L.T("固态") : media == 3 ? L.T("机械") : bus == 7 ? "USB" : "";
                string size = Math.Round(Num(o, "Size") / 1e9) >= 1000 ? (Num(o, "Size") / 1e12).ToString("0.#") + " TB" : Math.Round(Num(o, "Size") / 1e9) + " GB";
                Disks.Add(new[] { size + " " + type, health == 0 ? L.T("健康") : health == 1 ? L.T("有警告，请尽快备份") : health == 2 ? L.T("有故障，请尽快备份") : L.T("状态未知"), health == 1 || health == 2 ? "1" : "", Str(o, "FriendlyName") });
            }
        }

        void Settings()
        {
            const string inet = Sys.InetKey;
            string pid = Reg("HKCU", @"SOFTWARE\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice", "ProgId") as string;
            var h = pid == null ? null : Assoc.HandlerFor(pid);
            Browser = h != null && h.Name.Length > 0 ? h.Name : L.T("未知");

            object on = Reg("HKCU", inet, "ProxyEnable");
            string auto = Reg("HKCU", inet, "AutoConfigURL") as string;
            if (on is int && (int)on != 0)
            {
                Proxy = Reg("HKCU", inet, "ProxyServer") as string ?? L.T("已开启");
                int port = Sys.LocalProxyPort();
                if (port > 0)
                {
                    ProxyLocal = true;
                    int who = Sys.ListenerPid(port);
                    var proc = who == 0 ? null : Sys.Processes().FirstOrDefault(x => x.Id == who);
                    ProxyDead = who == 0;
                    Proxy = who == 0 ? L.F("{0}，已失效，会影响上网", Proxy) : proc != null && proc.Path != null ? L.F("由 {0} 提供", Path.GetFileNameWithoutExtension(proc.Path)) : Proxy;
                }
            }
            else if (!string.IsNullOrEmpty(auto)) Proxy = L.F("自动配置：{0}", auto);

            Downloads = Reg("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "{374DE290-123F-4565-9164-39C4925E467B}") as string
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            object hib = Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
            long size = 0;
            try { size = new FileInfo(Path.Combine(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), "hiberfil.sys")).Length; } catch { }
            Sleep = hib is int && (int)hib == 0 ? L.T("休眠已关闭") : size > 0 ? L.F("休眠文件占 {0}", Util.FormatSize(size)) : L.T("休眠已开启");
            object sense = Reg("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy", "01");
            Sense = sense is int && (int)sense == 1 ? L.T("已开启") : L.T("未开启");
            var av = new List<string>();
            foreach (var o in Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
                if ((Num(o, "productState") & 0x1000) != 0) av.Add(Str(o, "displayName"));
            NoAntivirus = av.Count == 0;
            Antivirus = av.Count > 0 ? string.Join(L.Comma, av.Distinct().ToArray()) : L.T("没有开启的防护");
        }

        /// <summary>
        /// 行为可疑的程序 → 原因。只看确实存在的行为：劫持其他程序启动、注入其他程序、用 WMI 藏自启动、把上网流量转到自己。
        /// 驱动、安全软件和代理工具本来就会这样做，不列出。
        /// </summary>
        /// <summary>{ 程序（找不到归属时为 null）, 文件, 原因 }</summary>
        /// <summary>这个文件是哪个程序放的：在同一家公司的程序里逐个追查，只有一个能对上时才算。</summary>
        static AppEntry OwnerOf(string path, List<AppEntry> apps)
        {
            string co = Sys.Company(path);
            var hit = new List<AppEntry>();
            foreach (var a in apps.Where(x => x.Kind != AppKind.Store && x.InstallLocation != null && (co.Length == 0 ? x.Importance >= 2 : Sys.SameCompany(co, x.Publisher))).Take(12))
                try
                {
                    var s = new LeftoverScanner(a);
                    s.Prepare(null, CancellationToken.None);
                    if (s.Trace.Has(path)) hit.Add(a);
                }
                catch { }
            return hit.Count == 1 ? hit[0] : null;
        }

        public static List<Tuple<AppEntry, string, string>> Suspects(List<AppEntry> apps)
        {
            var res = new List<Tuple<AppEntry, string, string>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Action<string, string> hit = delegate(string path, string why)
            {
                var a = apps.Where(x => x.InstallLocation != null && Util.IsUnder(path, x.InstallLocation)).OrderByDescending(x => x.InstallLocation.Length).FirstOrDefault();
                if (a != null && (a.Importance == 0 || Regex.IsMatch(a.Category, "安全|代理|驱动|硬件|开发|系统"))) return;
                // 找不到属于哪个程序：有有效签名的和 Windows 自己的文件不报
                if (a == null && (!File.Exists(path) || Util.IsUnder(path, win) || Sys.IsSigned(path))) return;
                if (a == null) a = OwnerOf(path, apps);
                if (seen.Add(a != null ? a.Name : path)) res.Add(Tuple.Create(a, path, why));
            };
            Sys.ForgetAuto();
            foreach (var kv in Sys.AutoTargets(CancellationToken.None))
                if (Regex.IsMatch(kv.Value, @"劫持|注入|WMI|hijack|inject", RegexOptions.IgnoreCase)) hit(kv.Key, kv.Value);
            int port = Sys.LocalProxyPort(), pid = port > 0 ? Sys.ListenerPid(port) : 0;
            var pr = pid == 0 ? null : Sys.Processes().FirstOrDefault(x => x.Id == pid);
            if (pr != null && pr.Path != null) hit(pr.Path, L.T("上网流量都经过它"));
            return res;
        }
    }

    class OverRow
    {
        public string Title = "", Sub = "", Value = "", Btn;
        public Color Tone = Theme.Sub;
        public int Kind;
        public string Num;       // 步骤序号；"✓" 表示已经做完
        public Action Go;
    }

    class DriveBar
    {
        public string Root;
        public long Total, Free;
        public long[] Seg;     // Windows / 应用和游戏 / 个人文件 / 可放心清理 / 其他；还没检查时为 null
    }

    /// <summary>概况页的内容：磁盘占用条、还能腾出更多、这台电脑、设置。</summary>
    class OverviewView : Canvas
    {
        public List<DriveBar> Drives = new List<DriveBar>();
        public string PlanNote = "";
        public List<OverRow> Gain = new List<OverRow>(), Pc = new List<OverRow>(), Settings = new List<OverRow>();
        public Action OpenDisk;

        public static readonly string[] SegNames = { "Windows", L.T("应用和游戏"), L.T("个人文件"), L.T("可放心清理"), L.T("其他") };
        static Color[] SegColors { get { return new[] { Color.FromArgb(120, 130, 160), Theme.Accent2, Theme.Violet, Theme.Accent, Theme.Dim }; } }

        protected override int Arrange(Graphics g)
        {
            int x = S(28), w = Theme.ClientWidth(this) - S(56), y = S(4);
            if (w < S(300)) return 0;
            if (g != null) g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            foreach (var d in Drives)
            {
                int lab = S(L.En ? 62 : 48), info = S(236);
                Txt(g, L.DriveCap(d.Root), Theme.UiBold, Theme.Text, x, y, lab, S(28));
                int st = State(d.Free, d.Total);
                TxtR(g, L.F("剩 {0} / {1}", Short(d.Free), Short(d.Total)) + "  ·  " + StateNames[st], Theme.Ui, st == 0 ? Theme.Danger : st == 1 ? Theme.Warn : Theme.Text, x + w, y, info, S(28));
                if (g != null) Bar(g, d, new RectangleF(x + lab, y + S(8), w - lab - info - S(12), S(12)));
                y += S(30);
            }
            if (Drives.Any(d => d.Seg != null))
            {
                int lx = x + S(L.En ? 62 : 48);
                y += S(4);
                for (int i = 0; i < SegNames.Length; i++)
                {
                    if (g != null) Theme.FillRound(g, SegColors[i], new RectangleF(lx, y + S(9), S(9), S(9)), S(3));
                    Txt(g, SegNames[i], Theme.Small, Theme.Sub, lx + S(15), y, S(140), S(28));
                    lx += S(15) + Measure(SegNames[i], Theme.Small) + S(20);
                }
                Button(g, L.T("看明细"), 0, x + w, y + S(15), OpenDisk);
                y += S(32);
            }
            y += S(22);

            int gap = S(40), lw = (int)((w - gap) * 0.54), rx = x + lw + gap, rw = w - lw - gap, ly = y, ry = y;
            ly = Section(g, L.T("跟着做，腾出空间"), x, ly);
            if (PlanNote.Length > 0) foreach (string note in PlanNote.Split('\n')) { Txt(g, note, Theme.Ui, Theme.Sub, x, ly - S(6), lw, S(22)); ly += S(22); }
            foreach (var r in Gain)
            {
                Line(g, x, ly, lw);
                int right = x + lw;
                if (r.Btn != null) right -= Button(g, r.Btn, r.Kind, right, ly + S(26), r.Go) + S(12);
                bool done = r.Num == "✓";
                int vw = r.Value.Length == 0 ? 0 : Measure(r.Value, Theme.UiBold) + S(4), tx = x + S(32), dot = S(20);
                if (g != null)
                {
                    var at = new RectangleF(x, ly + S(16), dot, dot);
                    Color c = r.Tone == Theme.Danger ? Theme.Danger : Theme.Accent;
                    if (done) Theme.DrawCheck(g, Rectangle.Round(at), 1);
                    else
                    {
                        Theme.FillRound(g, Color.FromArgb(40, c), at, dot / 2f);
                        Center(g, r.Num ?? "!", Theme.UiBold, c, x, ly + S(16), dot + 1, dot);
                    }
                }
                TxtR(g, r.Value, Theme.UiBold, done ? Theme.Sub : Theme.Text, right, ly, vw, S(52));
                Txt(g, r.Title, Theme.Ui, done ? Theme.Sub : Theme.Text, tx, done ? ly + S(16) : ly + S(7), right - vw - S(10) - tx, S(20));
                Txt(g, r.Sub, Theme.Small, r.Tone, tx, ly + S(27), right - vw - S(10) - tx, S(18));
                ly += S(52);
            }
            ry = Rows(g, L.T("这台电脑"), Pc, rx, ry, rw);
            ry = Rows(g, L.T("设置"), Settings, rx, ry + S(18), rw);
            return Math.Max(ly, ry) + S(20);
        }

        static readonly string[] StateNames = { L.T("快满了"), L.T("偏紧"), L.T("够用") };
        static int State(long free, long total) { return free < total / 10 ? 0 : free < total / 5 ? 1 : 2; }

        static int Section(Graphics g, string t, int x, int y) { Txt(g, t, Theme.UiBold, Theme.Text, x, y, S(300), S(24)); return y + S(30); }

        int Rows(Graphics g, string title, List<OverRow> rows, int x, int y, int w)
        {
            y = Section(g, title, x, y);
            foreach (var r in rows)
            {
                int h = r.Btn != null ? S(36) : S(28), right = x + w;
                if (r.Btn != null) right -= Button(g, r.Btn, 0, right, y + h / 2, r.Go) + S(10);
                Txt(g, r.Title, Theme.Ui, Theme.Sub, x, y, S(L.En ? 100 : 72), h);
                int vx = x + S(L.En ? 104 : 76);
                Txt(g, r.Value, Theme.Ui, r.Tone == Theme.Warn ? Theme.Warn : Theme.Text, vx, y, right - vx, h);
                y += h;
            }
            return y;
        }

        static void Bar(Graphics g, DriveBar d, RectangleF r)
        {
            Theme.FillRound(g, Theme.PanelHi, r, r.Height / 2);
            long[] seg = d.Seg ?? new[] { d.Total - d.Free };
            using (var clip = Theme.Round(r, r.Height / 2))
            {
                var st = g.Save();
                g.SetClip(clip, System.Drawing.Drawing2D.CombineMode.Intersect);
                float px = r.X;
                for (int i = 0; i < seg.Length; i++)
                {
                    float sw = (float)(r.Width * (double)seg[i] / Math.Max(1, d.Total));
                    if (sw <= 0) continue;
                    if (i == 3 && sw < 3) sw = 3;      // 能清理的部分再小也要看得见
                    using (var b = new SolidBrush(d.Seg == null ? SegColors[4] : SegColors[i])) g.FillRectangle(b, px, r.Y, sw, r.Height);
                    px += sw;
                }
                g.Restore(st);
            }
        }

        public static string Short(long b)
        {
            double gb = b / 1073741824.0;
            return gb >= 1024 ? (gb / 1024).ToString("0.0") + " TB" : gb >= 100 ? gb.ToString("0") + " GB" : gb >= 1 ? gb.ToString("0.0") + " GB" : Util.FormatSize(b);
        }
    }

    // =====================================================================
    //  概况页 + 全软件共用的一次磁盘检查
    // =====================================================================
    partial class MainForm
    {
        readonly Panel pageHome = new Panel();
        readonly OverviewView home = new OverviewView();
        PageHead homeHead;
        Btn homeClean, homeScan;
        PcInfo pc;
        List<Tuple<AppEntry, string, string>> suspects = new List<Tuple<AppEntry, string, string>>();

        ScanResult scan;
        bool scanning;
        int scanPct;
        string scanNote = "";
        CancellationTokenSource scanCts;
        readonly HashSet<string> driveOn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Chip> driveChips = new List<Chip>();

        void BuildHome()
        {
            homeHead = new PageHead(L.T("正在读取电脑信息"), "");
            homeClean = Action(L.T("清理"), null, 1, delegate { CleanSafe(); }, null);
            homeScan = new Btn(L.T("重新检查"), null, 0);
            homeScan.Click += delegate { ToggleScan(); };
            homeHead.Buttons(homeClean, homeScan);
            home.OpenDisk = delegate { Go(PDisk); };
            pageHome.Controls.Add(home);
            pageHome.Controls.Add(homeHead);
        }

        void ToggleScan() { if (scanning) scanCts.Cancel(); else { LoadPc(); RunScan(); } }

        bool pcLoading;
        int[] loose = { 0, 0, 0 };     // 桌面、下载、文档里散放的文件数
        Dictionary<string, long> steps;     // 今天做完的步骤：清理按字节、其他按个数累计；重新打开软件也保留

        Dictionary<string, long> Steps()
        {
            if (steps != null) return steps;
            steps = new Dictionary<string, long>();
            string[] p = Prefs.Get("steps", "").Split('|');
            long v;
            if (p[0] == DateTime.Now.ToString("yyyyMMdd"))
                foreach (string x in p.Skip(1)) { int i = x.IndexOf(':'); if (i > 0 && long.TryParse(x.Substring(i + 1), out v)) steps[x.Substring(0, i)] = v; }
            return steps;
        }

        /// <summary>add 为负数表示“看过了，都留着”。</summary>
        void StepDone(string key, long add)
        {
            long v;
            Steps().TryGetValue(key, out v);
            steps[key] = add < 0 ? (v > 0 ? v : -1) : Math.Max(0, v) + add;
            if (add < 0) steps["keep-" + key] = 1;     // 清掉一部分后再点“都留着”，剩下的也算看过
            Prefs.Set("steps", DateTime.Now.ToString("yyyyMMdd") + string.Concat(steps.Select(k => "|" + k.Key + ":" + k.Value)));
        }

        /// <summary>撤销之后，首页上做完的数量跟着减掉。</summary>
        void StepBack(string key, long n)
        {
            long v;
            if (!Steps().TryGetValue(key, out v) || v <= 0) return;
            steps.Remove(key);
            StepDone(key, Math.Max(0, v - n));
            if (steps[key] == 0) steps.Remove(key);
        }

        static string StepText(string key, long v)
        {
            return v < 0 ? L.T("看过了，都留着") : key == "junk" || key == "look" || key == "mine" ? L.F("已处理 {0}", OverviewView.Short(v)) : key == "apps" ? L.F("已卸载 {0} 个软件", v) :
                   key == "move" ? L.F("搬走 {0} 个文件", v) : key == "dup" ? L.F("去掉 {0} 个重复文件", v) : L.F("移动 {0} 个文件", v);
        }

        /// <summary>每个页面做完一步后的主按钮。</summary>
        Btn NextStep()
        {
            var b = new Btn(L.T("回首页看下一步"), null, 1);
            b.Click += delegate { if (result != null) { result = null; } Go(PHome); };
            return b;
        }

        /// <summary>三个常用文件夹。下载可能被用户移到别处，以系统登记的为准。</summary>
        static string[] CommonDirs(PcInfo info)
        {
            string dl = info != null && info.Downloads.Length > 0 && Directory.Exists(info.Downloads) ? info.Downloads : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            return new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), dl, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
        }

        static int[] LooseFiles(PcInfo info)
        {
            return CommonDirs(info).Select(d => { try { return Sorter.Blocked(d) != null ? 0 : Sorter.Plan(d, 0, CancellationToken.None).Count; } catch { return 0; } }).ToArray();
        }
        long quarBytes;     // 恢复区总共占用
        Dictionary<string, long> quarOn = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);     // 每个磁盘上占的

        /// <summary>恢复区在每个磁盘上占多少，在后台算，算完刷新首页。</summary>
        async void LoadQuarSys()
        {
            var v = await Task.Run(() => Util.FixedDrives().ToDictionary(d => d, d => QuarOn(d), StringComparer.OrdinalIgnoreCase));
            if (v.Count == quarOn.Count && v.All(k => quarOn.ContainsKey(k.Key) && quarOn[k.Key] == k.Value)) return;
            quarOn = v;
            UpdateHome();
        }

        async void LoadPc()
        {
            if (pcLoading) return;
            pcLoading = true;
            var now = apps;
            var info = await Task.Run(() => PcInfo.Read(now));
            LoadQuarSys();
            quarBytes = await Task.Run(() => { try { return Quarantine.List().Sum(b => b.Size); } catch { return 0L; } });
            pc = info;
            UpdateHome();
            var sus = await Task.Run(() => { try { return PcInfo.Suspects(now); } catch { return new List<Tuple<AppEntry, string, string>>(); } });
            suspects = sus;
            var lo = await Task.Run(() => LooseFiles(info));
            loose = lo;
            FolderChips();
            foreach (var a in now) { var s = sus.FirstOrDefault(x => x.Item1 == a); a.Suspect = s == null ? null : L.F("可疑：{0}", s.Item3); }
            foreach (ListViewItem li in lv.Items) li.SubItems[4].Text = ((AppEntry)li.Tag).ImportanceText;
            lv.Invalidate();
            FlowKinds();
            pcLoading = false;
            UpdateHome();
        }

        /// <summary>检查全部磁盘。只读，在后台进行，不影响其他操作。</summary>
        async void RunScan()
        {
            if (scanning) return;
            scanning = true;
            scanPct = 0;
            scanNote = "";
            scanCts = new CancellationTokenSource();
            CancellationToken tk = scanCts.Token;
            ShowScanState();
            var roots = Util.FixedDrives().ToList();
            int last = 0;
            Action<string, int> prog = delegate(string s, int p)
            {
                int t = Environment.TickCount;
                if (p == scanPct || unchecked(t - last) < 150) return;
                last = t;
                scanPct = p;
                try { BeginInvoke((Action)delegate { if (scanning) ShowScanState(); }); } catch { }
            };
            ScanResult r = null;
            try { r = await Task.Run(() => DiskScan.Run(roots, prog, tk)); }
            catch (OperationCanceledException) { scanNote = L.T("检查已停止。"); }
            catch (Exception ex) { scanNote = L.F("检查没有完成：{0}", ex.Message); }
            scanning = false;
            if (r != null) { scan = r; cleaned = null; curCat = null; }
            ScanChanged();
            if (pageOrg.Visible && orgMode == 2 && !isBusy && plan.All(p => p.Checked)) { orgNote = orgShown; PlanMove(); }     // 搬走或放回之后，候选文件跟着更新
        }

        /// <summary>扫描结果或磁盘筛选变了：清理、空间、概况三页一起更新。</summary>
        void ScanChanged()
        {
            RebuildJunk();
            RebuildDisk();
            UpdateHome();
            ShowScanState();
        }

        /// <summary>检查过程中三页的标题都显示进度。</summary>
        void ShowScanState()
        {
            foreach (var b in new[] { homeScan, junkScan, diskScan }) b.Say(scanning ? L.T("停止") : scan == null ? L.T("检查") : L.T("重新检查"));
            UpdateHomeHead();
            UpdateJunkHead();
            UpdateDiskHead();
        }

        static readonly string Checking = L.T("只读取，不改动文件。可以先用其他功能。");

        /// <summary>恢复区在这个磁盘上占了多少。</summary>
        static long QuarOn(string root)
        {
            try { return Quarantine.List().SelectMany(b => b.Dirs).Where(d => d.StartsWith(root, StringComparison.OrdinalIgnoreCase)).Sum(d => Util.DirSize(d, CancellationToken.None)); } catch { return 0; }
        }

        long SafeSize(string root)
        {
            return scan == null ? 0 : scan.Junk.Where(c => c.Level == 0).Sum(c => c.Items.Where(i => i.OnDrive(root)).Sum(i => i.Size));
        }

        void UpdateHomeHead()
        {
            homeHead.Toggle(homeClean, !scanning && scan != null && SafeSize(null) >= (10L << 20));
            if (scanning) { homeHead.Set(L.T("正在检查磁盘"), scanPct > 0 ? scanPct + "%" : "", Checking); return; }
            if (scan == null) { homeHead.Set(L.T("还没有检查磁盘"), "", scanNote.Length > 0 ? scanNote : L.T("检查后告诉你空间用在哪里、哪些可以清理。")); return; }
            var per = scan.Drives.Select(d => new KeyValuePair<string, long>(d.Root, SafeSize(d.Root))).Where(k => k.Value >= (10L << 20)).ToList();
            long all = per.Sum(k => k.Value);
            if (all == 0) { homeHead.Set(L.T("没有要清的垃圾"), "", GainRows().Any(r => r.Num != null && r.Num != "✓") ? L.T("下面几步还能腾出空间，看一眼再决定。") : L.T("没有值得清理的缓存和临时文件。")); return; }
            string what = L.T("都是临时文件、缓存和旧日志，清掉不影响使用。");
            homeHead.Set(L.T("可以放心腾出"), OverviewView.Short(all), per.Count == 1 ? what : string.Join(L.En ? ", " : L.T("，"), per.Select(k => L.DriveCap(k.Key) + " " + OverviewView.Short(k.Value)).ToArray()) + (L.En ? ". " : L.T("。")) + what);
            homeClean.Say(L.F("清理 {0}", OverviewView.Short(all)));
        }

        /// <summary>垃圾文件算在哪一段里，和 DiskScan 的归属规则一致。</summary>
        static int AreaOf(string path)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (Util.IsUnder(path, win)) return DiskStats.AWin;
            if (Util.IsUnder(path, Path.Combine(prof, "AppData")) || Util.IsUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))) return DiskStats.AApp;
            return Util.IsUnder(path, prof) ? DiskStats.AUser : DiskStats.AOther;
        }

        void UpdateHome()
        {
            var bars = new List<DriveBar>();
            foreach (string d in Util.FixedDrives())
            {
                var b = new DriveBar { Root = d };
                try { var di = new DriveInfo(d); b.Total = di.TotalSize; b.Free = di.AvailableFreeSpace; } catch { continue; }
                var st = scan == null ? null : scan.Drives.FirstOrDefault(x => x.Root == d);
                if (st != null)
                {
                    long[] a = (long[])st.Area.Clone();
                    long safe = 0;
                    foreach (var it in scan.Junk.Where(c => c.Level == 0).SelectMany(c => c.Items).Where(i => i.OnDrive(d)))
                    {
                        int k = AreaOf(it.FsPath);
                        if (a[k] < it.Size) k = Array.IndexOf(a, a.Max());
                        long take = Math.Min(a[k], it.Size);
                        a[k] -= take;
                        safe += take;
                    }
                    b.Seg = new[] { a[0], a[1], a[2], safe, a[3] };
                }
                bars.Add(b);
            }
            home.Drives = bars;
            home.Gain = GainRows();
            home.Pc = PcRows();
            home.Settings = SettingRows();
            UpdateHomeHead();
            home.Rebuild();
        }

        /// <summary>内容分布在哪个磁盘：“C 盘 1 GB，D 盘 2 GB”。只有一个磁盘时不说。</summary>
        string Where(Func<string, long> sizeOn)
        {
            if (scan == null || scan.Drives.Count < 2) return "";
            var p = scan.Drives.Select(d => new KeyValuePair<string, long>(L.DriveCap(d.Root), sizeOn(d.Root))).Where(k => k.Value > 0).ToList();
            return p.Count == 0 ? "" : p.Count == 1 ? p[0].Key + " · " : string.Join(L.T("，"), p.Select(k => k.Key + " " + OverviewView.Short(k.Value)).ToArray()) + " · ";
        }

        /// <summary>首页的步骤：从最省心的开始，做完的打勾留在原处。</summary>
        List<OverRow> GainRows()
        {
            var l = new List<OverRow>();
            foreach (var s in suspects.Take(3))
            {
                var a = s.Item1;
                string file = s.Item2;
                l.Add(new OverRow { Title = a != null ? a.Name : NameOf(file), Sub = L.F("可疑：{0}{1}", s.Item3, (a == null ? L.T("，不知道属于哪个程序") : "")), Tone = Theme.Danger, Btn = a != null ? L.T("卸载") : L.T("查看"), Go = delegate { if (a != null) SelectApp(a); else Reveal(file); } });
            }
            int n = 0;
            home.PlanNote = "";
            if (scan == null)
            {
                l.Add(new OverRow { Num = "1", Title = scanning ? L.T("正在检查磁盘…") : L.T("检查磁盘"), Sub = L.T("看清空间用在哪里，再告诉你先清什么"), Btn = scanning ? null : L.T("检查"), Go = ToggleScan });
                l.Add(new OverRow { Num = "2", Title = L.T("清理垃圾，卸载不用的软件"), Sub = L.T("清掉的残留和文件，恢复区里还能找回") });
                l.Add(new OverRow { Num = "3", Title = L.T("整理散放的文件"), Sub = L.T("先看清单再移动，随时可以撤销") });
                return l;
            }
            long done;
            Action<string, OverRow> add = delegate(string key, OverRow r)
            {
                if (r != null) r.Num = (++n).ToString();
                else if (Steps().TryGetValue(key, out done)) r = new OverRow { Num = "✓", Title = StepText(key, done) };
                if (r != null) l.Add(r);
            };

            Func<string, bool> kept = k => Steps().ContainsKey("keep-" + k);     // 用户看过并决定都留着的
            long safe = SafeSize(null);
            add("junk", safe < (10L << 20) ? null : new OverRow { Title = L.T("清理垃圾文件"), Sub = L.T("缓存、临时文件和旧日志，删了不影响使用"), Value = OverviewView.Short(safe), Btn = L.T("清理"), Go = delegate { if (!isBusy) CleanSafe(); } });

            var look = scan.Junk.Where(c => c.Level == 1 && c.Total >= (50L << 20)).OrderByDescending(c => c.Total).ToList();
            add("look", look.Count == 0 || kept("look") ? null : new OverRow { Title = L.T("看一眼，删掉不要的"), Sub = Where(r => look.SelectMany(c => c.Items).Where(i => i.OnDrive(r)).Sum(i => i.Size)) + string.Join(L.Comma, look.Take(3).Select(c => c.Name + " " + OverviewView.Short(c.Total)).ToArray()), Value = OverviewView.Short(look.Sum(c => c.Total)), Btn = L.T("查看"), Go = delegate { OpenJunk(look[0].Name); } });

            var un = Advisor.Unused(apps);
            add("apps", un.Count == 0 ? null : new OverRow { Title = L.F("卸载 {0} 个长期不用的软件", un.Count), Sub = Where(r => un.Where(a => a.InstallLocation != null && a.InstallLocation.StartsWith(r, StringComparison.OrdinalIgnoreCase)).Sum(a => a.Size)) + string.Join(L.Comma, un.Take(3).Select(a => a.Name).ToArray()), Value = OverviewView.Short(un.Sum(a => a.Size)), Btn = L.T("查看"), Go = ShowUnused });

            var mv = MoveCandidates();
            string to = MoveTarget();
            add("move", mv.Count == 0 || to == null ? null : new OverRow { Title = L.F("把旧视频搬到 {0}", L.Drive(to)), Sub = L.F("{0} 个，半年以上没改动", mv.Count), Value = OverviewView.Short(mv.Sum(f => f.Size)), Btn = L.T("查看"), Go = delegate { OpenOrganizer(2); } });

            long dup = dups == null ? 0 : dups.Sum(d => d.Save);
            add("dup", dups != null && dup == 0 || dups == null && Steps().ContainsKey("dup") ? null : new OverRow { Title = L.T("删掉重复的文件"), Sub = L.T("内容完全相同的，只留一份"), Value = dup > 0 ? OverviewView.Short(dup) : "", Btn = dup > 0 ? L.T("查看") : L.T("查找"), Go = delegate { OpenOrganizer(1); } });

            add("sort", loose.Sum() < 10 ? null : new OverRow { Title = L.T("整理散放的文件"), Sub = string.Join(L.Comma, new[] { L.T("桌面"), L.T("下载"), L.T("文档") }.Select((x, i) => loose[i] == 0 ? null : x + " " + L.F("{0} 个", loose[i])).Where(x => x != null).ToArray()), Btn = L.T("整理"), Go = delegate { int i = Array.IndexOf(loose, loose.Max()); PickCommon(i); OpenOrganizer(0); } });

            var mine = scan.Junk.Where(c => c.Level == 2 && c.Total >= (200L << 20)).OrderByDescending(c => c.Total).ToList();
            add("mine", mine.Count == 0 || kept("mine") ? null : new OverRow { Title = L.T("大文件和备份，由你决定"), Sub = Where(r => mine.SelectMany(c => c.Items).Where(i => i.OnDrive(r)).Sum(i => i.Size)) + string.Join(L.Comma, mine.Take(3).Select(c => c.Name + " " + OverviewView.Short(c.Total)).ToArray()), Value = OverviewView.Short(mine.Sum(c => c.Total)), Btn = L.T("查看"), Go = delegate { OpenJunk(mine[0].Name); } });

            if (quarBytes >= 200L << 20)
                l.Add(new OverRow { Num = (++n).ToString(), Title = L.T("清空恢复区"), Sub = Where(r => quarOn.ContainsKey(r) ? quarOn[r] : 0) + L.T("电脑一切正常、不用找回时再做"), Value = OverviewView.Short(quarBytes), Btn = L.T("查看"), Go = delegate { Go(PQuar); } });

            if (kept("look")) look.Clear();
            // 每个有东西可清的磁盘：做完前几步大约能剩多少（恢复区到期或清空后才真正腾出）
            Func<string, long> gainOn = r => SafeSize(r) + look.SelectMany(c => c.Items).Where(i => i.OnDrive(r)).Sum(i => i.Size) +
                un.Where(a => a.InstallLocation != null && a.InstallLocation.StartsWith(r, StringComparison.OrdinalIgnoreCase)).Sum(a => a.Size) +
                (to != null && !string.Equals(to, r, StringComparison.OrdinalIgnoreCase) ? mv.Where(f => f.Path.StartsWith(r, StringComparison.OrdinalIgnoreCase)).Sum(f => f.Size) : 0);
            // 系统盘始终排第一：大家最关心它；进恢复区的部分单独说，免得以为少了
            string sys = SysRoot();
            Func<string, long> laterOn = r => look.SelectMany(c => c.Items).Where(i => i.OnDrive(r) && Recoverable(i)).Sum(i => i.Size) + (quarOn.ContainsKey(r) ? quarOn[r] : 0);
            var can = scan.Drives.Where(d => gainOn(d.Root) + laterOn(d.Root) >= 512L << 20).OrderBy(d => !string.Equals(d.Root, sys, StringComparison.OrdinalIgnoreCase)).ThenBy(d => (double)d.Free / Math.Max(1, d.Total)).Take(2).ToList();
            foreach (var dr in can)
            {
                long now = dr.Free, later = laterOn(dr.Root), then = now + gainOn(dr.Root) - look.SelectMany(c => c.Items).Where(i => i.OnDrive(dr.Root) && Recoverable(i)).Sum(i => i.Size);
                try { now = new DriveInfo(dr.Root).AvailableFreeSpace; then += now - dr.Free; } catch { }
                home.PlanNote += (home.PlanNote.Length > 0 ? "\n" : "") + L.F("{0}现在剩 {1}，做完约 {2}{3}。", L.DriveCap(dr.Root), OverviewView.Short(now), OverviewView.Short(then), later >= 512L << 20 ? L.F("，清空恢复区后约 {0}", OverviewView.Short(then + later)) : "");
            }
            if (can.Count == 0 && n == 0) home.PlanNote = L.T("都做完了，磁盘很干净。");
            return l;
        }

        List<OverRow> PcRows()
        {
            var l = new List<OverRow>();
            if (pc == null) { l.Add(new OverRow { Title = L.T("正在读取…") }); return l; }
            Action<string, string> add = delegate(string k, string v) { if (v.Length > 0) l.Add(new OverRow { Title = k, Value = v }); };
            add(L.T("系统"), pc.Os);
            add(L.T("处理器"), pc.Cpu);
            add(L.T("内存"), pc.Memory);
            add(L.T("显卡"), pc.Gpu);
            for (int i = 0; i < pc.Disks.Count; i++)
                l.Add(new OverRow { Title = pc.Disks.Count > 1 ? L.F("硬盘 {0}", (i + 1)) : L.T("硬盘"), Value = L.F("{0}，{1}", pc.Disks[i][0], pc.Disks[i][1]), Tone = pc.Disks[i][2] == "1" ? Theme.Warn : Theme.Sub });
            return l;
        }

        static void Open(string uri) { try { Process.Start(uri); } catch { } }

        List<OverRow> SettingRows()
        {
            var l = new List<OverRow>();
            if (apps.Count > 0) l.Add(new OverRow { Title = L.T("软件"), Value = L.F("{0} 个", apps.Count), Btn = L.T("管理"), Go = delegate { Go(PApps); } });
            if (pc == null) return l;
            if (pc.StartCount >= 0) l.Add(new OverRow { Title = L.T("开机启动"), Value = L.F("{0} 个程序", pc.StartCount), Btn = L.T("管理"), Go = delegate { Go(PStart); } });
            if (pc.Browser.Length > 0 && pc.Browser != L.T("未知")) l.Add(new OverRow { Title = L.T("浏览器"), Value = pc.Browser, Btn = L.T("更改"), Go = delegate { Go(PAssoc); } });
            l.Add(new OverRow { Title = L.T("网络代理"), Value = pc.Proxy, Tone = pc.ProxyDead ? Theme.Warn : Theme.Sub, Btn = L.T("更改"), Go = delegate { Open("ms-settings:network-proxy"); } });
            l.Add(new OverRow { Title = L.T("下载位置"), Value = pc.Downloads, Btn = L.T("更改"), Go = delegate { Open("ms-settings:savelocations"); } });
            l.Add(new OverRow { Title = L.T("自动清理"), Value = pc.Sense, Btn = L.T("更改"), Go = delegate { Open("ms-settings:storagesense"); } });
            l.Add(new OverRow { Title = L.T("电源"), Value = pc.Sleep, Btn = L.T("更改"), Go = delegate { Open("ms-settings:powersleep"); } });
            l.Add(new OverRow { Title = L.T("病毒防护"), Value = pc.Antivirus, Tone = pc.NoAntivirus ? Theme.Warn : Theme.Sub, Btn = L.T("查看"), Go = delegate { Open("ms-settings:windowsdefender"); } });
            return l;
        }

        // ---------------- 磁盘筛选：清理页和空间页共用 ----------------

        void DriveChipsInto(Panel bar, ref int x, int y)
        {
            foreach (string d in Util.FixedDrives())
            {
                var c = new Chip(d.TrimEnd('\\'));
                c.Tag = d;
                c.Checked = true;
                driveOn.Add(d);
                c.Location = new Point(x, y);
                x += c.Width + S(6);
                c.Changed += delegate(object o, EventArgs e)
                {
                    string r = (string)((Chip)o).Tag;
                    if (!driveOn.Remove(r)) driveOn.Add(r);
                    if (driveOn.Count == 0) driveOn.Add(r);
                    foreach (Chip k in driveChips) k.Checked = driveOn.Contains((string)k.Tag);
                    ScanChanged();
                };
                driveChips.Add(c);
                bar.Controls.Add(c);
            }
        }
    }
}
