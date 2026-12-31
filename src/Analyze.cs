using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>文件类型分类。</summary>
    static class FileCats
    {
        public const int Game = 7, System = 10, Other = 11, Unread = 12, Data = 13, Count = 14;
        public static readonly string[] Names = {
            L.T("视频"), L.T("图片"), L.T("音频"), L.T("文档"), L.T("压缩包"), L.T("安装包"), L.T("程序"), L.T("游戏"), L.T("代码"), L.T("虚拟磁盘"),
            "Windows", L.T("其他"), L.T("系统保留"), L.T("程序数据")
        };
        public static readonly Color[] Colors = {
            Color.FromArgb(139, 124, 255), Color.FromArgb(56, 189, 248), Color.FromArgb(244, 114, 182), Color.FromArgb(61, 245, 196),
            Color.FromArgb(255, 190, 110), Color.FromArgb(255, 138, 101), Color.FromArgb(96, 165, 250), Color.FromArgb(250, 204, 21),
            Color.FromArgb(52, 211, 153), Color.FromArgb(255, 107, 129), Color.FromArgb(92, 108, 190), Color.FromArgb(142, 150, 176),
            Color.FromArgb(84, 92, 116), Color.FromArgb(190, 148, 120)
        };
        static readonly Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        static FileCats()
        {
            string[] sets = {
                "mp4 mkv avi mov wmv flv webm m4v ts rmvb rm mpg mpeg 3gp vob",
                "jpg jpeg png gif bmp webp tif tiff heic raw cr2 nef psd svg ico dds tga",
                "mp3 wav flac aac ogg m4a wma ape opus mid",
                "pdf doc docx xls xlsx ppt pptx txt md rtf csv epub mobi odt tex chm",
                "zip rar 7z tar gz bz2 xz zst cab tgz",
                "msi iso img msix appx msixbundle appxbundle msp apk",
                "exe dll sys ocx pyd so node drv mui cpl scr",
                "pak bin dat assets bundle vpk mix big wad cache db sqlite ldb bik unity3d upk arc forge rpf ress resource bnk wem ucas utoc pck",
                "py js ts cs cpp c h hpp java go rs html css json xml yaml yml ipynb pyc class jar whl lib obj pdb o a map",
                "vdi vhd vhdx vmdk qcow2 wim esd"
            };
            for (int i = 0; i < sets.Length; i++)
                foreach (string e in sets[i].Split(' ')) map[e] = i == Game ? Data : i;   // .dat / .bin 只有在游戏库里才算游戏
        }

        public static int Of(string ext)
        {
            int c;
            return map.TryGetValue(ext, out c) ? c : Other;
        }

        /// <summary>放在普通位置时，多半是用户自己的内容。</summary>
        public static bool Personal(int cat) { return cat <= 4; }
    }

    /// <summary>一条清理建议。</summary>
    class Suggestion
    {
        public string Title = "", Detail = "", ActionText = "";
        public long Size;
        public int Level;   // 与 JunkItem.LevelNames 相同
        public int Kind;    // 0 垃圾分类, 1 卸载程序, 2 文件, 3 提示
        public object Ref;
    }

    /// <summary>
    /// 根据空间分析结果、垃圾扫描结果和程序列表，生成按安全程度排好序的清理建议。
    /// 原则：能确定是垃圾的才说“放心清理”；涉及个人文件、程序数据的一律只给“确认后清理”或“仅供参考”。
    /// </summary>
    static class Advisor
    {
        public static readonly string[] LevelNames = JunkItem.LevelNames;

        static bool OnDrives(string path, List<DiskStats> parts)
        {
            if (path == null) return false;
            foreach (var p in parts) if (path.StartsWith(p.Root, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static bool InProgramArea(string path)
        {
            if (path.IndexOf("\\Windows\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("\\Program Files", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("\\ProgramData\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("\\steamapps\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("\\Package Cache\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("\\AppData\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("\\" + Quarantine.FolderName + "\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            foreach (var a in Guard.KnownApps)
                if (a.InstallLocation != null && !a.LocationGuessed && Util.IsUnder(path, a.InstallLocation)) return true;
            return false;
        }

        /// <summary>st 为所选磁盘合并后的统计。垃圾分类、可卸载的程序、旧文件，按安全程度排序。</summary>
        public static List<Suggestion> Build(DiskStats st, List<JunkCategory> junk, List<AppEntry> apps)
        {
            var parts = st.Parts.Count > 0 ? st.Parts : new List<DiskStats> { st };
            var list = new List<Suggestion>();
            var junkPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in junk)
            {
                foreach (var it in c.Items) junkPaths.Add(it.FsPath);
                var on = c.Items.Where(i => OnDrives(i.RecycleDrive ?? i.FsPath, parts)).ToList();
                if (on.Count == 0) continue;
                list.Add(new Suggestion { Title = c.Name, Detail = c.Hint, Size = on.Sum(i => i.Size), Level = c.Level, Kind = 0, Ref = c, ActionText = L.T("查看") });
            }
            foreach (var a in Unused(apps).Where(a => OnDrives(a.InstallLocation, parts)).Take(15))
                list.Add(new Suggestion { Title = L.F("卸载「{0}」", a.Name), Detail = a.ImportanceWhy, Size = a.Size, Level = 1, Kind = 1, Ref = a, ActionText = L.T("查看") });

            int nArc = 0;
            foreach (var f in st.Files.Where(f => f.Size >= 100L << 20).OrderByDescending(x => x.Size))
            {
                if (junkPaths.Contains(f.Path) || f.Ctx != 0 && f.Ctx != 2 || InProgramArea(f.Path)) continue;
                double days = (DateTime.Now - f.Modified).TotalDays;
                bool inst = f.Cat == 5 && days >= 90, arc = f.Cat == 4 && days >= 365 && f.Size >= (500L << 20);
                if (!inst && !arc || ++nArc > 20) continue;
                list.Add(new Suggestion { Title = System.IO.Path.GetFileName(f.Path), Detail = L.F("{0}没有改动", (inst ? L.T("安装包，") : L.T("压缩包，")) + JunkItem.Ago((int)days)), Size = f.Size, Level = inst ? 1 : 2, Kind = 2, Ref = f.Path, ActionText = L.T("定位") });
            }
            foreach (var p in parts)
                try
                {
                    var hib = new System.IO.FileInfo(System.IO.Path.Combine(p.Root, "hiberfil.sys"));
                    if (hib.Exists && hib.Length >= (2L << 30))
                        list.Add(new Suggestion { Title = L.T("休眠文件"), Detail = L.T("从不用“休眠”时可以关闭：管理员命令行运行 powercfg -h off（快速启动也会关闭）"), Size = hib.Length, Level = 2, Kind = 3 });
                }
                catch { }
            return list.OrderBy(x => x.Level).ThenByDescending(x => x.Size).ToList();
        }

        /// <summary>长期不用、占空间大的程序。装在另一个程序目录里的组件不重复计算。</summary>
        public static List<AppEntry> Unused(List<AppEntry> apps)
        {
            var l = apps.Where(a => a.Importance == 3 && a.Size >= (100L << 20)).OrderByDescending(a => a.Size).ToList();
            return l.Where(a => !l.Any(o => o != a && o.InstallLocation != null && a.InstallLocation != null &&
                                            !string.Equals(o.InstallLocation, a.InstallLocation, StringComparison.OrdinalIgnoreCase) && Util.IsUnder(a.InstallLocation, o.InstallLocation))).ToList();
        }
    }

    /// <summary>空间分析左侧面板：概况卡片 + 文件类型环形图 + 图例 + 文件新旧分布。</summary>
    class AnalysisView : Flat
    {
        DiskStats st;
        readonly List<KeyValuePair<Rectangle, int>> zones = new List<KeyValuePair<Rectangle, int>>();   // 可点击的行：0–99 类型，100+ 新旧
        int hot = -1, picked = -1, age = -1, cur = -1;     // cur：键盘所在的行
        public event Action<int> Picked;
        static readonly string[] AgeNames = { L.T("30 天内"), L.T("1 – 6 个月"), L.T("6 – 12 个月"), L.T("1 – 3 年"), L.T("3 年以上"), L.T("半年以上合计") };
        static Color[] AgeColors { get { return new[] { Theme.Accent, Theme.Accent2, Theme.Violet, Theme.Warn, Theme.Danger, Theme.Sub }; } }

        public DiskStats Stats
        {
            get { return st; }
            set { st = value; picked = age = -1; Invalidate(); }
        }

        /// <summary>当前筛选：文件类型和新旧可以同时选；-1 表示不限。</summary>
        public int Current { get { return picked; } }
        public int Age { get { return age; } }
        public void Clear() { picked = age = -1; Invalidate(); }

        /// <summary>新旧分段 5 是“半年以上”，包含 2、3、4。</summary>
        public static bool InAge(FileStat f, int a) { return a < 0 || (a == 5 ? f.Age >= 2 : f.Age == a); }

        void Toggle(int z)
        {
            if (z >= 100) age = age == z - 100 ? -1 : z - 100; else picked = z == picked ? -1 : z;
            Invalidate();
            if (Picked != null) Picked(z);
        }

        public static string NameOf(int zone) { return zone >= 100 ? AgeNames[zone - 100] : FileCats.Names[zone]; }

        int Hit(Point p) { foreach (var z in zones) if (z.Key.Contains(p)) return z.Value; return -1; }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h >= 0) Toggle(h);
            base.OnMouseDown(e);
        }

        // ---- 键盘：上下键移动，回车或空格筛选 ----
        public AnalysisView() { Focusable(); AccessibleName = L.T("按类型和时间筛选文件"); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnGotFocus(EventArgs e) { if (cur < 0 && zones.Count > 0) cur = zones[0].Value; base.OnGotFocus(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int at = zones.FindIndex(z => z.Value == cur);
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                if (zones.Count > 0) cur = zones[Math.Max(0, Math.Min(zones.Count - 1, at + (e.KeyCode == Keys.Up ? -1 : 1)))].Value;
                e.Handled = true;
                Invalidate();
            }
            else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && at >= 0)
            {
                e.Handled = e.SuppressKeyPress = true;
                Toggle(cur);
            }
            else base.OnKeyDown(e);
        }

        void Zone(Graphics g, Rectangle r, int id)
        {
            zones.Add(new KeyValuePair<Rectangle, int>(r, id));
            bool on = id == picked || id - 100 == age && age >= 0;
            if (on || id == hot) Theme.FillRound(g, on ? Theme.PanelHi : Theme.Panel, r, S(5));
            if (id == cur && Focused && KeyNavFilter.On) Theme.DrawRound(g, Theme.Accent2, new Rectangle(r.X + 1, r.Y, r.Width - 3, r.Height - 1), S(5));
        }

        static int S(int v) { return Theme.S(v); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            int w = Width - S(4);
            zones.Clear();
            if (st == null)
            {
                return;
            }

            int top = S(8), side = S(184);
            int d = S(L.En ? 170 : 184);
            Rectangle pr = new Rectangle(S(4), top, d, d);
            var order = Enumerable.Range(0, st.CatSize.Length).Where(i => st.CatSize[i] > 0).OrderByDescending(i => i == FileCats.Unread ? -1 : st.CatSize[i]).ToList();
            long total = Math.Max(1, order.Sum(i => st.CatSize[i]));
            float a = -90f;
            foreach (int i in order)
            {
                float sweep = 360f * st.CatSize[i] / total;
                if (sweep < 0.4f) { a += sweep; continue; }
                using (var b = new SolidBrush(FileCats.Colors[i])) g.FillPie(b, pr, a, sweep);
                a += sweep;
            }
            a = -90f;
            using (var pen = new Pen(Theme.Bg, Math.Max(1.5f, S(2))))
                foreach (int i in order)
                {
                    double rad = a * Math.PI / 180;
                    g.DrawLine(pen, pr.X + d / 2f, pr.Y + d / 2f, pr.X + d / 2f + (float)Math.Cos(rad) * d / 2f, pr.Y + d / 2f + (float)Math.Sin(rad) * d / 2f);
                    a += 360f * st.CatSize[i] / total;
                }
            int hole = (int)(d * 0.60f);
            using (var b = new SolidBrush(Theme.Bg)) g.FillEllipse(b, pr.X + (d - hole) / 2, pr.Y + (d - hole) / 2, hole, hole);
            using (var bf = new Font("Segoe UI", 13f * Prefs.Zoom, FontStyle.Bold))
                TextRenderer.DrawText(g, Util.FormatSize(st.Used), bf, new Rectangle(pr.X, pr.Y + d / 2 - S(24), d, S(28)), Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, L.F("{0} 已用", (st.Parts.Count > 1 ? L.F("{0} 个磁盘", st.Parts.Count) : st.Root.TrimEnd('\\'))), Theme.Small, new Rectangle(pr.X, pr.Y + d / 2 + S(4), d, S(18)), Theme.Sub,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // ---- 图例 ----
            int lx = pr.Right + S(20), ly = top - S(2), rowH = S(21), lw = w - lx;
            int shown = 0, room = order.Count <= 10 ? 10 : order.Contains(FileCats.Unread) ? 8 : 9;
            long rest = 0;
            foreach (int i in order)
            {
                if (shown >= room && order.Count > 10 && i != FileCats.Unread) { rest += st.CatSize[i]; continue; }
                if (i != FileCats.Unread) Zone(g, new Rectangle(lx - S(6), ly + shown * rowH, lw + S(8), rowH), i);
                LegendRow(g, lx, ly + shown * rowH, lw, rowH, FileCats.Colors[i], FileCats.Names[i], st.CatSize[i], total);
                shown++;
            }
            if (rest > 0) LegendRow(g, lx, ly + shown * rowH, lw, rowH, Theme.Border, L.T("更多类型"), rest, total);

            // ---- 文件新旧分布 ----
            int ay = top + side + S(18);
            TextRenderer.DrawText(g, L.T("多久没改动"), Theme.UiBold, new Rectangle(S(2), ay, w, S(18)), Theme.Sub, fl);
            ay += S(24);
            var ages = st.AgeSize.Take(5).Concat(new[] { st.AgeSize[2] + st.AgeSize[3] + st.AgeSize[4] }).ToArray();
            int lab = S(86), val = S(124), ah = S(26);
            for (int i = 0; i < 6; i++)
            {
                int y = ay + i * ah;
                Zone(g, new Rectangle(-S(2), y - S(2), w + S(4), ah), 100 + i);
                TextRenderer.DrawText(g, AgeNames[i], Theme.Ui, new Rectangle(S(2), y, lab, ah - S(4)), Theme.Text, fl);
                RectangleF bar = new RectangleF(lab + S(6), y + S(6), w - lab - val - S(14), S(8));
                Theme.FillRound(g, Theme.PanelHi, bar, bar.Height / 2);
                float frac = (float)((double)ages[i] / Math.Max(1, st.Bytes));
                if (frac > 0) Theme.FillRound(g, AgeColors[i], new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * frac), bar.Height), bar.Height / 2);
                string t = Util.FormatSize(ages[i]) + "  ·  " + (100.0 * ages[i] / Math.Max(1, st.Bytes)).ToString("0") + "%";
                TextRenderer.DrawText(g, t, Theme.Small, new Rectangle(w - val, y, val, ah - S(4)), Theme.Sub, fl | TextFormatFlags.Right);
            }
        }

        static void LegendRow(Graphics g, int x, int y, int w, int h, Color c, string name, long size, long total)
        {
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            int dot = S(9), vw = S(102);
            Theme.FillRound(g, c, new RectangleF(x, y + (h - dot) / 2f, dot, dot), S(3));
            TextRenderer.DrawText(g, name, Theme.Small, new Rectangle(x + dot + S(8), y, w - vw - dot - S(10), h), Theme.Text, fl);
            double pct = 100.0 * size / total;
            TextRenderer.DrawText(g, Util.FormatSize(size) + "  " + (pct < 0.1 ? "<0.1" : pct.ToString("0.0")) + "%", Theme.Small,
                new Rectangle(x + w - vw, y, vw, h), Theme.Sub, fl | TextFormatFlags.Right);
        }
    }
}
