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
        public string Os = "", Cpu = "", Memory = "", Gpu = "", Browser = "", Proxy = "未开启", Downloads = "", Sleep = "", Antivirus = "", Sense = "";
        public List<string[]> Disks = new List<string[]>();     // { 名称, 类型和健康状态, "1" 表示有问题 }
        public int StartCount = -1;
        public bool ProxyLocal;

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
                Cpu = Regex.Replace(Regex.Replace(Str(o, "Name"), @"\((R|TM)\)|\bCPU\b|Processor|\d+-Core|with Radeon.*|@.*$", " "), @"\s+", " ").Trim() + "，" + Num(o, "NumberOfCores") + " 核";
            long mem = 0, speed = 0;
            foreach (var o in Query(cv, "SELECT Capacity, ConfiguredClockSpeed FROM Win32_PhysicalMemory")) { mem += Num(o, "Capacity"); speed = Math.Max(speed, Num(o, "ConfiguredClockSpeed")); }
            if (mem > 0) Memory = (mem >> 30) + " GB" + (speed > 0 ? "，" + speed + " MHz" : "");
            var gpus = new List<string>();
            foreach (var o in Query(cv, "SELECT Name, PNPDeviceID FROM Win32_VideoController"))
            {
                string n = Str(o, "Name");
                if (!Str(o, "PNPDeviceID").StartsWith("PCI", StringComparison.OrdinalIgnoreCase) || gpus.Any(x => x.StartsWith(n))) continue;
                gpus.Add(n + VideoMemory(n));
            }
            Gpu = string.Join("；", gpus.OrderByDescending(x => x.Contains("GB")).ToArray());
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
                if (v is long && (long)v >= (1L << 30)) return "，" + Math.Round((long)v / 1073741824.0) + " GB";
            }
            return "";
        }

        void Storage()
        {
            foreach (var o in Query(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk"))
            {
                long media = Num(o, "MediaType"), bus = Num(o, "BusType"), health = Num(o, "HealthStatus");
                string type = bus == 17 ? "NVMe 固态" : media == 4 ? "固态" : media == 3 ? "机械" : bus == 7 ? "USB" : "";
                string size = Math.Round(Num(o, "Size") / 1e9) >= 1000 ? (Num(o, "Size") / 1e12).ToString("0.#") + " TB" : Math.Round(Num(o, "Size") / 1e9) + " GB";
                Disks.Add(new[] { size + " " + type, health == 0 ? "健康" : health == 1 ? "有警告，请尽快备份" : health == 2 ? "有故障，请尽快备份" : "状态未知", health == 1 || health == 2 ? "1" : "", Str(o, "FriendlyName") });
            }
        }

        void Settings()
        {
            const string inet = Sys.InetKey;
            string pid = Reg("HKCU", @"SOFTWARE\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice", "ProgId") as string;
            var h = pid == null ? null : Assoc.HandlerFor(pid);
            Browser = h != null && h.Name.Length > 0 ? h.Name : "未知";

            object on = Reg("HKCU", inet, "ProxyEnable");
            string auto = Reg("HKCU", inet, "AutoConfigURL") as string;
            if (on is int && (int)on != 0)
            {
                Proxy = Reg("HKCU", inet, "ProxyServer") as string ?? "已开启";
                int port = Sys.LocalProxyPort();
                if (port > 0)
                {
                    ProxyLocal = true;
                    int who = Sys.ListenerPid(port);
                    var proc = who == 0 ? null : Sys.Processes().FirstOrDefault(x => x.Id == who);
                    Proxy = who == 0 ? Proxy + "，已失效，会影响上网" : proc != null && proc.Path != null ? "由 " + Path.GetFileNameWithoutExtension(proc.Path) + " 提供" : Proxy;
                }
            }
            else if (!string.IsNullOrEmpty(auto)) Proxy = "自动配置：" + auto;

            Downloads = Reg("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "{374DE290-123F-4565-9164-39C4925E467B}") as string
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            object hib = Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
            long size = 0;
            try { size = new FileInfo(Path.Combine(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), "hiberfil.sys")).Length; } catch { }
            Sleep = hib is int && (int)hib == 0 ? "休眠已关闭" : size > 0 ? "休眠文件占 " + Util.FormatSize(size) : "休眠已开启";
            object sense = Reg("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy", "01");
            Sense = sense is int && (int)sense == 1 ? "已开启" : "未开启";
            var av = new List<string>();
            foreach (var o in Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
                if ((Num(o, "productState") & 0x1000) != 0) av.Add(Str(o, "displayName"));
            Antivirus = av.Count > 0 ? string.Join("、", av.Distinct().ToArray()) : "没有开启的防护";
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
                if (Regex.IsMatch(kv.Value, "劫持|注入|WMI")) hit(kv.Key, kv.Value);
            int port = Sys.LocalProxyPort(), pid = port > 0 ? Sys.ListenerPid(port) : 0;
            var pr = pid == 0 ? null : Sys.Processes().FirstOrDefault(x => x.Id == pid);
            if (pr != null && pr.Path != null) hit(pr.Path, "上网流量都经过它");
            return res;
        }
    }

    class OverRow
    {
        public string Title = "", Sub = "", Value = "", Btn;
        public Color Tone = Theme.Sub;
        public int Kind;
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
        public List<OverRow> Gain = new List<OverRow>(), Pc = new List<OverRow>(), Settings = new List<OverRow>();
        public Action OpenDisk;

        public static readonly string[] SegNames = { "Windows", "应用和游戏", "个人文件", "可放心清理", "其他" };
        static readonly Color[] SegColors = { Color.FromArgb(120, 130, 160), Theme.Accent2, Theme.Violet, Theme.Accent, Color.FromArgb(74, 82, 106) };

        protected override int Arrange(Graphics g)
        {
            int x = S(28), w = Theme.ClientWidth(this) - S(56), y = S(4);
            if (w < S(300)) return 0;
            if (g != null) g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            foreach (var d in Drives)
            {
                int lab = S(48), info = S(150);
                Txt(g, d.Root.TrimEnd('\\', ':') + " 盘", Theme.UiBold, Theme.Text, x, y, lab, S(28));
                bool low = d.Free < d.Total / 10;
                TxtR(g, "剩 " + Short(d.Free) + " / " + Short(d.Total), Theme.Ui, low ? Theme.Warn : Theme.Text, x + w, y, info, S(28));
                if (g != null) Bar(g, d, new RectangleF(x + lab, y + S(8), w - lab - info - S(12), S(12)));
                y += S(30);
            }
            if (Drives.Any(d => d.Seg != null))
            {
                int lx = x + S(48);
                y += S(4);
                for (int i = 0; i < SegNames.Length; i++)
                {
                    if (g != null) Theme.FillRound(g, SegColors[i], new RectangleF(lx, y + S(9), S(9), S(9)), S(3));
                    Txt(g, SegNames[i], Theme.Small, Theme.Sub, lx + S(15), y, S(90), S(28));
                    lx += S(15) + Measure(SegNames[i], Theme.Small) + S(20);
                }
                Button(g, "看明细", 0, x + w, y + S(15), OpenDisk);
                y += S(32);
            }
            y += S(22);

            int gap = S(40), lw = (int)((w - gap) * 0.54), rx = x + lw + gap, rw = w - lw - gap, ly = y, ry = y;
            ly = Section(g, "还能腾出更多", x, ly);
            foreach (var r in Gain)
            {
                Line(g, x, ly, lw);
                int right = x + lw;
                if (r.Btn != null) right -= Button(g, r.Btn, r.Kind, right, ly + S(26), r.Go) + S(12);
                int vw = r.Value.Length == 0 ? 0 : Measure(r.Value, Theme.UiBold) + S(4);
                TxtR(g, r.Value, Theme.UiBold, Theme.Text, right, ly, vw, S(52));
                Txt(g, r.Title, Theme.Ui, Theme.Text, x, ly + S(7), right - vw - S(10) - x, S(20));
                Txt(g, r.Sub, Theme.Small, r.Tone, x, ly + S(27), right - vw - S(10) - x, S(18));
                ly += S(52);
            }
            ry = Rows(g, "这台电脑", Pc, rx, ry, rw);
            ry = Rows(g, "设置", Settings, rx, ry + S(18), rw);
            return Math.Max(ly, ry) + S(20);
        }

        static int Section(Graphics g, string t, int x, int y) { Txt(g, t, Theme.UiBold, Theme.Text, x, y, S(300), S(24)); return y + S(30); }

        int Rows(Graphics g, string title, List<OverRow> rows, int x, int y, int w)
        {
            y = Section(g, title, x, y);
            foreach (var r in rows)
            {
                int h = r.Btn != null ? S(36) : S(28), right = x + w;
                if (r.Btn != null) right -= Button(g, r.Btn, 0, right, y + h / 2, r.Go) + S(10);
                Txt(g, r.Title, Theme.Ui, Theme.Sub, x, y, S(72), h);
                Txt(g, r.Value, Theme.Ui, r.Tone == Theme.Warn ? Theme.Warn : Theme.Text, x + S(76), y, right - x - S(76), h);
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
            homeHead = new PageHead("正在读取电脑信息", "");
            homeClean = Action("清理", null, 1, delegate { CleanSafe(); }, null);
            homeScan = new Btn("重新检查", null, 0);
            homeScan.Click += delegate { ToggleScan(); };
            homeHead.Buttons(homeClean, homeScan);
            home.OpenDisk = delegate { Go(PDisk); };
            pageHome.Controls.Add(home);
            pageHome.Controls.Add(homeHead);
        }

        void ToggleScan() { if (scanning) scanCts.Cancel(); else { LoadPc(); RunScan(); } }

        bool pcLoading;
        long quarBytes;

        async void LoadPc()
        {
            if (pcLoading) return;
            pcLoading = true;
            var now = apps;
            var info = await Task.Run(() => PcInfo.Read(now));
            quarBytes = await Task.Run(() => { try { return Quarantine.List().Sum(b => b.Size); } catch { return 0L; } });
            pc = info;
            UpdateHome();
            var sus = await Task.Run(() => { try { return PcInfo.Suspects(now); } catch { return new List<Tuple<AppEntry, string, string>>(); } });
            suspects = sus;
            foreach (var a in now) { var s = sus.FirstOrDefault(x => x.Item1 == a); a.Suspect = s == null ? null : "可疑：" + s.Item3; }
            foreach (ListViewItem li in lv.Items) li.SubItems[4].Text = ((AppEntry)li.Tag).ImportanceText;
            lv.Invalidate();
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
            catch (OperationCanceledException) { scanNote = "检查已停止。"; }
            catch (Exception ex) { scanNote = "检查没有完成：" + ex.Message; }
            scanning = false;
            if (r != null) { scan = r; cleaned = null; curCat = null; }
            ScanChanged();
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
            foreach (var b in new[] { homeScan, junkScan, diskScan }) b.Say(scanning ? "停止" : scan == null ? "检查" : "重新检查");
            UpdateHomeHead();
            UpdateJunkHead();
            UpdateDiskHead();
        }

        static readonly string Checking = "检查时只读取，不改动任何文件。可以先用其他功能。";

        long SafeSize(string root)
        {
            return scan == null ? 0 : scan.Junk.Where(c => c.Level == 0).Sum(c => c.Items.Where(i => i.OnDrive(root)).Sum(i => i.Size));
        }

        void UpdateHomeHead()
        {
            homeHead.Toggle(homeClean, !scanning && scan != null && SafeSize(null) >= (10L << 20));
            if (scanning) { homeHead.Set("正在检查磁盘", scanPct > 0 ? scanPct + "%" : "", Checking); return; }
            if (scan == null) { homeHead.Set("还没有检查磁盘", "", scanNote.Length > 0 ? scanNote : "检查后告诉你空间用在哪里、哪些可以清理。"); return; }
            var per = scan.Drives.Select(d => new KeyValuePair<string, long>(d.Root, SafeSize(d.Root))).Where(k => k.Value >= (10L << 20)).ToList();
            long all = per.Sum(k => k.Value);
            if (all == 0) { homeHead.Set("没有要清的垃圾", "", GainRows().Count > 1 ? "下面这些还能腾出空间，看一眼再决定。" : "没有值得清理的缓存和临时文件。"); return; }
            string what = "都是临时文件、缓存和旧日志，清掉不影响使用。";
            homeHead.Set((per.Count == 1 ? per[0].Key.TrimEnd('\\', ':') + " 盘" : "") + "可以放心腾出", OverviewView.Short(all),
                per.Count == 1 ? what : string.Join("，", per.Select(k => k.Key.TrimEnd('\\', ':') + " 盘 " + OverviewView.Short(k.Value)).ToArray()) + "。" + what);
            homeClean.Say("清理 " + OverviewView.Short(all));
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
            var p = scan.Drives.Select(d => new KeyValuePair<string, long>(d.Root.TrimEnd('\\', ':') + " 盘", sizeOn(d.Root))).Where(k => k.Value > 0).ToList();
            return p.Count == 0 ? "" : p.Count == 1 ? p[0].Key + " · " : string.Join("，", p.Select(k => k.Key + " " + OverviewView.Short(k.Value)).ToArray()) + " · ";
        }

        List<OverRow> GainRows()
        {
            var l = new List<OverRow>();
            foreach (var s in suspects.Take(3))
            {
                var a = s.Item1;
                string file = s.Item2;
                l.Add(new OverRow { Title = a != null ? a.Name : NameOf(file), Sub = "可疑：" + s.Item3 + (a == null ? "，不知道属于哪个程序" : ""), Tone = Theme.Danger, Btn = "查看", Go = delegate { if (a != null) SelectApp(a); else Reveal(file); } });
            }
            var un = Advisor.Unused(apps);
            if (un.Count > 0)
                l.Add(new OverRow { Title = "卸载长期不用的 " + un.Count + " 个程序", Sub = Where(d => un.Where(a => a.InstallLocation != null && a.InstallLocation.StartsWith(d, StringComparison.OrdinalIgnoreCase)).Sum(a => a.Size)) + string.Join("、", un.Take(3).Select(a => a.Name).ToArray()), Value = OverviewView.Short(un.Sum(a => a.Size)), Btn = "查看", Go = delegate { ShowUnused(); } });
            if (scan != null)
            {
                var mv = MoveCandidates();
                string to = MoveTarget();
                if (mv.Count > 0 && to != null)
                    l.Add(new OverRow { Title = "把旧视频搬到 " + to.TrimEnd('\\', ':') + " 盘", Sub = mv.Count + " 个，半年以上没改动", Value = OverviewView.Short(mv.Sum(f => f.Size)), Btn = "查看", Go = delegate { OpenOrganizer(2); } });
                foreach (var c in scan.Junk.Where(c => c.Level > 0 && c.Total >= (200L << 20)).OrderBy(c => c.Level).ThenByDescending(c => c.Total).Take(4))
                {
                    var cat = c;
                    l.Add(new OverRow { Title = c.Name, Sub = Where(d => cat.Items.Where(i => i.OnDrive(d)).Sum(i => i.Size)) + c.Hint, Tone = c.Name == "旧的 Windows" ? Theme.Warn : Theme.Sub, Value = OverviewView.Short(c.Total), Btn = "查看", Go = delegate { OpenJunk(cat.Name); } });
                }
                if (quarBytes >= 200L << 20)
                    l.Add(new OverRow { Title = "隔离区", Sub = "已清除内容的备份，确认不用恢复就可以抹除", Value = OverviewView.Short(quarBytes), Btn = "查看", Go = delegate { Go(PQuar); } });
                l.Add(new OverRow { Title = "重复文件", Sub = "找出内容完全相同的文件，只留一份", Btn = "查找", Go = delegate { OpenOrganizer(1); } });
            }
            else l.Add(new OverRow { Title = scanning ? "正在检查磁盘…" : "检查磁盘后显示", Sub = "旧安装包、回收站、旧视频和重复文件" });
            return l;
        }

        List<OverRow> PcRows()
        {
            var l = new List<OverRow>();
            if (pc == null) { l.Add(new OverRow { Title = "正在读取…" }); return l; }
            Action<string, string> add = delegate(string k, string v) { if (v.Length > 0) l.Add(new OverRow { Title = k, Value = v }); };
            add("系统", pc.Os);
            add("处理器", pc.Cpu);
            add("内存", pc.Memory);
            add("显卡", pc.Gpu);
            for (int i = 0; i < pc.Disks.Count; i++)
                l.Add(new OverRow { Title = pc.Disks.Count > 1 ? "硬盘 " + (i + 1) : "硬盘", Value = pc.Disks[i][0] + "，" + pc.Disks[i][1], Tone = pc.Disks[i][2] == "1" ? Theme.Warn : Theme.Sub });
            return l;
        }

        static void Open(string uri) { try { Process.Start(uri); } catch { } }

        List<OverRow> SettingRows()
        {
            var l = new List<OverRow>();
            if (apps.Count > 0) l.Add(new OverRow { Title = "应用", Value = apps.Count + " 个", Btn = "管理", Go = delegate { Go(PApps); } });
            if (pc == null) return l;
            if (pc.StartCount >= 0) l.Add(new OverRow { Title = "开机启动", Value = pc.StartCount + " 个程序", Btn = "管理", Go = delegate { Go(PStart); } });
            l.Add(new OverRow { Title = "浏览器", Value = pc.Browser, Btn = "更改", Go = delegate { Go(PAssoc); } });
            l.Add(new OverRow { Title = "网络代理", Value = pc.Proxy, Tone = pc.Proxy.Contains("已失效") ? Theme.Warn : Theme.Sub, Btn = "更改", Go = delegate { Open("ms-settings:network-proxy"); } });
            l.Add(new OverRow { Title = "下载位置", Value = pc.Downloads, Btn = "更改", Go = delegate { Open("ms-settings:savelocations"); } });
            l.Add(new OverRow { Title = "自动清理", Value = pc.Sense, Btn = "更改", Go = delegate { Open("ms-settings:storagesense"); } });
            l.Add(new OverRow { Title = "电源", Value = pc.Sleep, Btn = "更改", Go = delegate { Open("ms-settings:powersleep"); } });
            l.Add(new OverRow { Title = "病毒防护", Value = pc.Antivirus, Tone = pc.Antivirus.StartsWith("没有") ? Theme.Warn : Theme.Sub, Btn = "查看", Go = delegate { Open("ms-settings:windowsdefender"); } });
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
