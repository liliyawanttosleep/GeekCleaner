using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GeekCleaner
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
#if SELFTEST
            if (args.Length >= 2 && args[0] == "--selftest") { if (args.Length > 2) SelfTest.Part = args[2]; Environment.ExitCode = SelfTest.Run(args[1]); return; }
            if (args.Length >= 2 && args[0] == "--assoctest") { Environment.ExitCode = SelfTest.AssocTest(args[1], args.Length > 2 && args[2] == "dialog"); return; }
#endif
            Force.EnablePrivileges();   // 激活取得所有权/还原等特权，才能清除顽固文件与注册表项
            Theme.Init();
            Application.AddMessageFilter(new KeyNavFilter());
            var f = new MainForm();
#if SELFTEST
            if (args.Length == 2 && args[0] == "--shot") f.ShotDir = args[1]; // 开发用：自动截图后退出
#endif
            Application.Run(f);
        }
    }

    /// <summary>主窗口外壳、应用页、卸载流程。其他页面在 Overview / PageJunk / PageDisk / Organize / Pages2。</summary>
    partial class MainForm : Form
    {
        const int PHome = 0, PApps = 1, PJunk = 2, PDisk = 3, POrg = 4, PStart = 5, PAssoc = 6, PQuar = 7;

        readonly Sidebar side = new Sidebar();
        readonly Panel content = new Panel(), pageApps = new Panel(), pageResult = new Panel();
        Panel[] pages;
        readonly Label status = new Label();
        readonly Btn cancel = new Btn("取消", null, 0) { Small = true, Visible = false };
        readonly BusyBar busyBar = new BusyBar();
        readonly List<Btn> actionBtns = new List<Btn>();
        readonly ToolTip tips = new ToolTip();
        CancellationTokenSource cts = new CancellationTokenSource();
        bool isBusy;
        int lastReport;
        public string ShotDir;

        // 应用页
        readonly DarkList lv = new DarkList();
        readonly AppDetail detail = new AppDetail();
        PageHead appsHead;
        SearchBox search;
        Btn purposeBtn;
        readonly List<Chip> kindChips = new List<Chip>();
        readonly Dictionary<AppEntry, ListViewItem> itemMap = new Dictionary<AppEntry, ListViewItem>();
        List<AppEntry> apps = new List<AppEntry>();
        int sortCol = 0, gen = 0, kindFilter = 0;
        string purpose;
        bool sortAsc = true;

        static int S(int v) { return Theme.S(v); }

        public MainForm()
        {
            Text = "GeekCleaner";
            Font = Theme.Ui;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            ClientSize = new Size(S(1180), S(740));
            MinimumSize = new Size(S(1120), S(660));
            StartPosition = FormStartPosition.CenterScreen;
            HandleCreated += delegate { Theme.DarkTitle(this); };

            side.Items = new[] { "概况", "应用", "清理", "空间", "整理文件", "开机启动", "默认应用", "隔离区" };
            side.Glyphs = new[] { "\uE80F", "\uE71D", "\uEA99", "\uEDA2", "\uE8B7", "\uE7E8", "\uE7AC", "\uE7B8" };
            side.Dock = DockStyle.Left;
            side.SelectedChanged += delegate { ShowPage(side.Selected); };

            var statusPanel = new Panel { Dock = DockStyle.Bottom, Height = S(36), BackColor = Theme.Bg };
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.Padding = new Padding(S(26), 0, 0, 0);
            status.ForeColor = Theme.Sub;
            status.AutoEllipsis = true;
            status.UseMnemonic = false;
            var cp = new Panel { Dock = DockStyle.Right, Width = cancel.Width + S(24), BackColor = Theme.Bg };
            cancel.SetBounds(0, S(4), cancel.Width, S(26));
            cancel.Click += delegate { cts.Cancel(); status.Text = status.Text.StartsWith("请在弹出") ? "正在取消，请先关掉卸载窗口…" : "正在取消…"; };
            cp.Controls.Add(cancel);
            busyBar.Dock = DockStyle.Top;
            statusPanel.Controls.Add(status);
            statusPanel.Controls.Add(cp);
            statusPanel.Controls.Add(busyBar);

            content.Dock = DockStyle.Fill;
            content.BackColor = Theme.Bg;
            BuildHome();
            BuildApps();
            BuildResult();
            BuildJunk();
            BuildDisk();
            BuildOrg();
            BuildStart();
            BuildAssoc();
            BuildQuar();
            pages = new[] { pageHome, pageApps, pageJunk, pageDisk, pageOrg, pageStart, pageAssoc, pageQuar };
            foreach (Panel p in pages.Concat(new[] { pageResult }))
            {
                p.Dock = DockStyle.Fill;
                p.BackColor = Theme.Bg;
                p.Visible = false;
                content.Controls.Add(p);
            }
            Controls.Add(content);
            Controls.Add(statusPanel);
            Controls.Add(side);
            side.TabIndex = 0;
            content.TabIndex = 1;
            statusPanel.TabIndex = 2;
            ScanChanged();
            side.Selected = PHome;
            ShowPage(PHome);
            Shown += delegate
            {
                side.Focus();
                LoadApps();
                if (ShotDir != null) RunShots();
                else { Task.Run(() => { try { Quarantine.PurgeExpired(); Mover.Tidy(); } catch { } }); ReportRecheck(); } // 隔离区里超过保留期的内容
            };
        }

        void Go(int page)
        {
            if (side.Selected != page) { side.Selected = page; ShowPage(page); }
            else if (page == PApps) ShowPage(page);
        }

        /// <summary>用键盘换页后，焦点总是落在这一页的主要列表上。</summary>
        void FocusPage(int i)
        {
            KeyNavFilter.On = true;
            Control c = i == PApps ? (result != null ? (Control)resOk : lv) : i == PJunk ? fileList : i == PDisk ? diskList : i == POrg ? orgList : i == PStart ? startList : i == PAssoc ? typeList : i == PQuar ? (Control)quarList : side;
            c.Focus();
            Invalidate(true);
        }

        void ShowPage(int i)
        {
            bool res = i == PApps && result != null;
            for (int k = 0; k < pages.Length; k++) pages[k].Visible = k == i && !res;
            pageResult.Visible = res;
            if (!isBusy) status.Text = "";
            if (appsStale && !isBusy && (i == PHome || i == PApps)) { appsStale = false; LoadApps(); }
            if (scanStale && scan != null && (i == PHome || i == PJunk || i == PDisk)) { scanStale = false; RunScan(); }
            switch (i)
            {
                case PHome: if (apps.Count > 0) { UpdateHome(); LoadPc(); } break;
                case PApps: lv.Fit(); break;
                case PJunk: fileList.Fit(); break;
                case PDisk: diskList.Fit(); break;
                case POrg: orgList.Fit(); break;
                case PStart: startList.Fit(); LoadStart(); break;
                case PAssoc: typeList.Fit(); handList.Fit(); if (!assocLoaded) LoadAssoc(); break;
                case PQuar: LoadQuar(); break;
            }
        }

        /// <summary>Ctrl+1…8 切换页面，Ctrl+F 搜索，F5 刷新，Esc 取消或清空搜索。</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            int p = side.Selected;
            if ((k & Keys.Modifiers) == Keys.Control)
            {
                int n = (int)(k & Keys.KeyCode) - (int)Keys.D1;
                if (n >= 0 && n < pages.Length) { Go(n); FocusPage(n); return true; }
            }
            bool onResult = p == PApps && result != null;
            SearchBox box = onResult ? null : p == PApps ? search : p == PJunk ? junkSearch : p == PDisk ? diskSearch : p == PStart ? startSearch : null;
            if (k == (Keys.Control | Keys.F) && box != null) { box.Box.Focus(); box.Box.SelectAll(); return true; }
            if (k == Keys.F5)
            {
                if (p == PApps) LoadApps(); else if (p == PStart) LoadStart(); else if (p == PAssoc) LoadAssoc(); else if (p == PQuar) LoadQuar(); else if (p != POrg) RunScan();
                return true;
            }
            if (k == Keys.Escape)
            {
                if (isBusy) { cts.Cancel(); return true; }
                if (box != null && box.Box.Text.Length > 0) { box.Box.Text = ""; return true; }
                if (onResult) { CloseResult(); return true; }
            }
            return base.ProcessCmdKey(ref msg, k);
        }

        Btn Action(string text, string glyph, int kind, EventHandler h, string tip)
        {
            var b = new Btn(text, glyph, kind);
            b.Click += delegate(object o, EventArgs e) { if (!isBusy) h(o, e); };
            if (tip != null) tips.SetToolTip(b, tip);
            actionBtns.Add(b);
            return b;
        }

        ContextMenuStrip NewMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
            menu.ShowImageMargin = false;
            menu.BackColor = Theme.Panel;
            menu.ForeColor = Theme.Text;
            menu.Font = Theme.Ui;
            return menu;
        }

        /// <summary>items 依次为：文字, Action, 文字, Action…；文字为 "-" 时是分隔线（后面不跟 Action）。</summary>
        ContextMenuStrip PopMenu(Func<bool> can, params object[] items)
        {
            var m = NewMenu();
            for (int i = 0; i < items.Length; i++)
            {
                string t = (string)items[i];
                if (t == "-") { m.Items.Add(new ToolStripSeparator()); continue; }
                var a = (Action)items[++i];
                string[] tk = t.Split('\t');     // “文字\t快捷键”
                m.Items.Add(new ToolStripMenuItem(tk[0], null, delegate { a(); }) { ForeColor = Theme.Text, ShortcutKeyDisplayString = tk.Length > 1 ? tk[1] : null });
            }
            m.Opening += delegate(object o, System.ComponentModel.CancelEventArgs e) { e.Cancel = !can(); };
            return m;
        }

        /// <summary>“更多”按钮：不常用的操作都收在这里。</summary>
        Btn More(params object[] items)
        {
            var m = PopMenu(() => !isBusy, items);
            Btn b = null;
            b = Action("更多", null, 0, delegate { m.Show(b, new Point(b.Width, b.Height + S(4)), ToolStripDropDownDirection.BelowLeft); }, null);
            return b;
        }

        static Panel Wrap() { return new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(28), 0, S(20), 0), BackColor = Theme.Bg }; }

        bool changing, closeAfter;     // 正在改动文件；停下来以后关闭窗口

        /// <summary>改动进行到一半时关窗口：先停下来，再关闭。再点一次则立即关闭。</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (isBusy && changing && !closeAfter && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (!Dlg.Ask(this, "正在处理，要停止并关闭吗？", "会先做完手上的这一个文件，已经做完的保留。", "停止并关闭", false)) return;
                if (!isBusy) { BeginInvoke((Action)Close); return; }
                closeAfter = true;
                cts.Cancel();
                status.Text = "正在停止，马上关闭…";
            }
            base.OnFormClosing(e);
        }

        void SetBusy(bool busy, string msg)
        {
            if (busy) cts = new CancellationTokenSource();
            isBusy = busy;
            changing = busy && msg.Length > 4 && "清除移动恢复放回抹除删除清理卸载核对".Contains(msg.Substring(2, 2));
            if (!busy && closeAfter) { closeAfter = false; BeginInvoke((Action)Close); }
            busyBar.Active = busy;
            cancel.Visible = busy;
            status.Text = msg;
            foreach (Btn b in actionBtns) b.Enabled = !busy && (b.Can == null || b.Can());
        }

        void Report(string s)
        {
            int t = Environment.TickCount;
            if (unchecked(t - lastReport) < 80) return;
            lastReport = t;
            if (s.Length > 160) s = s.Substring(0, 160) + "…";
            try { BeginInvoke((Action)delegate { if (isBusy) status.Text = s; }); } catch { }
        }

        static void Reveal(string path)
        {
            try
            {
                if (File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        // =====================================================================
        //  应用页
        // =====================================================================

        void BuildApps()
        {
            appsHead = new PageHead("应用", "");
            search = new SearchBox("搜索名称、用途或公司");
            search.Width = S(210);
            search.List = lv;
            search.Box.TextChanged += delegate { FillList(); };
            var un = unBtn = Action("卸载", null, 1, delegate { DoUninstall(false); }, "运行程序自带的卸载，再清除残留");
            un.Can = () => lv.SelectedIndices.Count > 0;
            un.Enabled = false;
            var more = More(
                "强制删除", (Action)delegate { DoUninstall(true); },
                "更新", (Action)UpdateSelected,
                "修改或修复", (Action)Modify,
                "打开位置", (Action)OpenLocation,
                "-",
                "检查全部更新", (Action)delegate { Winget("upgrade --include-unknown"); },
                "继续清除留下的内容", (Action)ResumeClear,
                "重新读取列表\tF5", (Action)LoadApps);
            appsHead.Buttons(un, more, search);

            var bar = new Panel { Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Bg };
            int x = S(28);
            string[] kinds = { "全部", "长期不用", "绿色软件", "商店应用" };
            for (int i = 0; i < kinds.Length; i++)
            {
                var c = new Chip(kinds[i]) { Radio = true, Checked = i == 0, Tag = i, Location = new Point(x, S(2)) };
                x += c.Width + S(6);
                c.Changed += delegate(object o, EventArgs e) { SetKind((int)((Chip)o).Tag); };
                kindChips.Add(c);
                bar.Controls.Add(c);
            }
            purposeBtn = new Btn("全部用途  ▾", null, 0) { Small = true, Height = S(28) };
            purposeBtn.Location = new Point(x + S(10), S(2));
            purposeBtn.Click += delegate
            {
                var m = NewMenu();
                Action<string, string> add = delegate(string text, string val) { m.Items.Add(new ToolStripMenuItem(text, null, delegate { purpose = val; purposeBtn.Say((val ?? "全部用途") + "  ▾"); FillList(); }) { ForeColor = val == purpose ? Theme.Accent : Theme.Text }); };
                add("全部用途", null);
                foreach (string g in Knowledge.Groups)
                {
                    int n = apps.Count(a => Knowledge.GroupOf(a) == g);
                    if (n > 0) add(g + "  " + n, g);
                }
                m.Show(purposeBtn, new Point(0, purposeBtn.Height + S(4)));
            };
            bar.Controls.Add(purposeBtn);

            lv.Dock = DockStyle.Fill;
            lv.MultiSelect = true;
            lv.RowHeight(S(46));
            lv.Columns.Add("名称", S(260));
            lv.Columns.Add("用途", S(112));
            lv.Columns.Add("大小", S(90), HorizontalAlignment.Right);
            lv.Columns.Add("上次使用", S(100), HorizontalAlignment.Right);
            lv.Columns.Add("建议", S(100));
            lv.FillColumn = 0;
            lv.SortColumn = 0;
            lv.EmptyText = "正在读取…";
            lv.SubGetter = li => ((AppEntry)li.Tag).Function;
            lv.IconGetter = li => { var a = (AppEntry)li.Tag; return (a.IconImg as Image) ?? Theme.LetterIcon(a.Name); };
            lv.PillColor = (li, col) => col == 4 ? (((AppEntry)li.Tag).Suspect != null ? Theme.Danger : AppDetail.LevelColors[((AppEntry)li.Tag).Importance]) : Color.Empty;
            lv.ColumnClick += delegate(object o, ColumnClickEventArgs e)
            {
                if (sortCol == e.Column) sortAsc = !sortAsc; else { sortCol = e.Column; sortAsc = !(e.Column == 2 || e.Column == 3); }
                SortApps();
                FillList();
            };
            lv.SelectedIndexChanged += delegate { DetailSoon(); };
            lv.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Delete && !isBusy) DoUninstall(false); };

            var menu = PopMenu(() => !isBusy && lv.SelectedItems.Count > 0,
                "卸载\tDel", (Action)delegate { DoUninstall(false); },
                "强制删除", (Action)delegate { DoUninstall(true); },
                "更新", (Action)UpdateSelected,
                "修改或修复", (Action)Modify,
                "-",
                "打开位置", (Action)OpenLocation,
                "打开注册表位置", (Action)OpenRegedit,
                "只从列表移除", (Action)RemoveEntry,
                "在网上搜索", (Action)delegate { var a = Sel(); if (a != null) Open("https://www.bing.com/search?q=" + Uri.EscapeDataString(a.Name)); },
                "-");
            var pm = new ToolStripMenuItem("改用途为") { ForeColor = Theme.Text };
            var dd = NewMenu();
            pm.DropDown = dd;
            foreach (string g in Knowledge.Groups)
            {
                string grp = g;
                dd.Items.Add(new ToolStripMenuItem(g, null, delegate { SetPurpose(grp); }) { ForeColor = Theme.Text });
            }
            menu.Items.Add(pm);
            lv.ContextMenuStrip = menu;

            var wrap = Wrap();
            detail.Dock = DockStyle.Bottom;
            detail.Height = S(138);
            detail.Visible = false;
            wrap.Controls.Add(lv);
            wrap.Controls.Add(detail);
            pageApps.Controls.Add(wrap);
            pageApps.Controls.Add(bar);
            pageApps.Controls.Add(appsHead);
        }

        void SetKind(int k)
        {
            kindFilter = k;
            foreach (Chip c in kindChips) c.Checked = (int)c.Tag == k;
            FillList();
        }

        Btn unBtn;

        bool appsStale, scanStale;     // 从隔离区恢复过内容，程序列表和磁盘检查结果已经过时
        bool detailDue;

        /// <summary>点另一行时会先取消选择再选中：合并成一次处理，避免详情栏一收一放让列表跳动。</summary>
        void DetailSoon()
        {
            if (detailDue || !IsHandleCreated) return;
            detailDue = true;
            BeginInvoke((Action)delegate { detailDue = false; ShowDetail(); });
        }

        void ShowDetail()
        {
            var sel = new List<AppEntry>();
            foreach (ListViewItem li in lv.SelectedItems) sel.Add((AppEntry)li.Tag);
            if (sel.Count == 1) detail.Show(sel[0]); else if (sel.Count > 1) detail.ShowMany(sel); else detail.Show(null);
            bool was = detail.Visible;
            detail.Visible = sel.Count > 0;
            unBtn.Enabled = !isBusy && unBtn.Can();
            if (!was && sel.Count == 1) lv.SelectedItems[0].EnsureVisible();
        }

        void SetPurpose(string g)
        {
            foreach (ListViewItem li in lv.SelectedItems)
            {
                Knowledge.SetGroup((AppEntry)li.Tag, g);
                li.SubItems[1].Text = g;
            }
            lv.Invalidate();
        }

        /// <summary>从别的页面过来，选中某个程序。</summary>
        void SelectApp(AppEntry a)
        {
            CloseResult();
            Go(PApps);
            search.Box.Text = "";
            purpose = null;
            purposeBtn.Say("全部用途  ▾");
            SetKind(0);
            ListViewItem li;
            if (!itemMap.TryGetValue(a, out li)) return;
            lv.Pick(li.Index);
            lv.Focus();
        }

        void ShowUnused()
        {
            CloseResult();
            Go(PApps);
            sortCol = 2;
            sortAsc = false;
            SortApps();
            SetKind(1);
        }

        List<AppEntry> SelAll()
        {
            var l = new List<AppEntry>();
            foreach (ListViewItem li in lv.SelectedItems) l.Add((AppEntry)li.Tag);
            if (l.Count == 0) Dlg.Info(this, "先选择程序", "在列表里点一下程序；按住 Ctrl 或 Shift 可以选多个。");
            return l;
        }

        AppEntry Sel()
        {
            var l = SelAll();
            return l.Count == 0 ? null : l[0];
        }

        async void LoadApps()
        {
            if (isBusy) return;
            bool first = apps.Count == 0;
            SetBusy(true, "正在读取程序列表…");
            int g = ++gen;
            List<AppEntry> list;
            try { list = await Task.Run(() => AppScanner.ScanAll()); }
            catch (Exception ex) { SetBusy(false, "读取程序列表失败：" + ex.Message); return; }
            apps = list;
            lv.EmptyText = "没有匹配的程序";
            SortApps();
            FillList();
            SetBusy(false, "");
            LoadDetails(g, list);
            LoadPc();
            UpdateHome();
            if (first && ShotDir == null) RunScan();
        }

        void SortApps()
        {
            Comparison<AppEntry> c;
            switch (sortCol)
            {
                case 1: c = (a, b) => string.Compare(Knowledge.GroupOf(a), Knowledge.GroupOf(b), StringComparison.CurrentCultureIgnoreCase); break;
                case 2: c = (a, b) => a.Size.CompareTo(b.Size); break;
                case 3: c = (a, b) => a.LastUsed.CompareTo(b.LastUsed); break;
                case 4: c = (a, b) => { int r = b.Importance.CompareTo(a.Importance); return r != 0 ? r : b.Size.CompareTo(a.Size); }; break;
                default: c = (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
            }
            apps = (sortAsc ? apps.OrderBy(a => a, Comparer<AppEntry>.Create(c)) : apps.OrderByDescending(a => a, Comparer<AppEntry>.Create(c))).ToList();
            lv.SortColumn = sortCol;
            lv.SortAsc = sortAsc;
        }

        bool KindOk(AppEntry a)
        {
            if (purpose != null && Knowledge.GroupOf(a) != purpose) return false;
            return kindFilter == 0 || (kindFilter == 1 ? a.Importance == 3 : kindFilter == 2 ? a.Kind == AppKind.Portable : a.Kind == AppKind.Store);
        }

        static string[] Row(AppEntry a) { return new[] { a.Name, Knowledge.GroupOf(a), Util.FormatSize(a.Size), a.UsedText, a.ImportanceText }; }

        void FillList()
        {
            string q = search.Box.Text.Trim();
            var keep = new HashSet<AppEntry>();
            foreach (ListViewItem li in lv.SelectedItems) keep.Add((AppEntry)li.Tag);
            int at = -1;
            lv.BeginUpdate();
            lv.Items.Clear();
            itemMap.Clear();
            foreach (var a in apps)
            {
                if (!KindOk(a) || q.Length > 0 && (a.Name + "\n" + a.Publisher + "\n" + a.FunctionText).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                var li = new ListViewItem(Row(a)) { Tag = a };
                lv.Items.Add(li);
                itemMap[a] = li;
                if (keep.Contains(a)) { li.Selected = true; if (at < 0) at = lv.Items.Count - 1; }
            }
            lv.EndUpdate();
            lv.Fit();
            if (at >= 0) { lv.SetAnchor(at); lv.EnsureVisible(at); }
            ShowDetail();
            UpdateAppsHead();
        }

        void UpdateAppsHead()
        {
            var un = Advisor.Unused(apps);
            if (apps.Count == 0) { appsHead.Set("应用", "", "正在读取…"); return; }
            bool all = lv.Items.Count == apps.Count;
            appsHead.Set("应用", all ? apps.Count + " 个" : lv.Items.Count + " / " + apps.Count,
                un.Count > 0 ? un.Count + " 个长期没用，卸载可腾出 " + OverviewView.Short(un.Sum(a => a.Size)) + "。" : "没有发现长期不用的程序。");
        }

        /// <summary>后台加载图标并计算缺失的大小。</summary>
        void LoadDetails(int g, List<AppEntry> list)
        {
            Task.Run(delegate
            {
                int n = 0;
                var prefetch = AppScanner.ReadPrefetch();
                foreach (var a in list)
                {
                    if (g != gen || IsDisposed) return;
                    try { AppScanner.Enrich(a, prefetch); } catch { a.DetailsLoaded = true; }
                    Bitmap bmp = null;
                    try
                    {
                        string p = a.DisplayIcon;
                        if (p != null) p = Util.Norm(Regex.Replace(p.Trim().Trim('"'), @",\s*-?\d+$", ""));
                        if ((p == null || !File.Exists(p)) && a.MainExe != null) p = a.MainExe;
                        if ((p == null || !File.Exists(p)) && a.InstallLocation != null && a.Kind != AppKind.Store)
                        {
                            try { p = Directory.GetFiles(a.InstallLocation, "*.exe").FirstOrDefault(); } catch { p = null; }
                        }
                        if (p != null && File.Exists(p))
                            using (var ico = Icon.ExtractAssociatedIcon(p)) bmp = ico.ToBitmap();
                    }
                    catch { }
                    long size = a.Size;
                    AppEntry app = a;
                    bool last = ++n == list.Count;
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            if (g != gen) return;
                            app.Size = size;
                            if (bmp != null) app.IconImg = bmp;
                            AppScanner.Advise(app);
                            Knowledge.Classify(app);
                            ListViewItem li;
                            if (itemMap.TryGetValue(app, out li) && li.ListView != null)
                            {
                                string[] row = Row(app);
                                for (int k = 1; k < row.Length; k++) li.SubItems[k].Text = row[k];
                                lv.Invalidate(li.Bounds);
                            }
                            if (detail.Current == app) detail.Invalidate();
                            if (last)
                            {
                                UpdateAppsHead();
                                UpdateHome();
                            }
                        });
                    }
                    catch { return; }
                }
            });
        }

        void OpenLocation()
        {
            var a = Sel();
            if (a == null) return;
            if (a.InstallLocation != null && Directory.Exists(a.InstallLocation)) Process.Start("explorer.exe", "\"" + a.InstallLocation + "\"");
            else Dlg.Info(this, "找不到安装位置", "「" + a.Name + "」没有登记安装位置。");
        }

        void OpenRegedit()
        {
            var a = Sel();
            if (a == null) return;
            if (a.RegPath == null) { Dlg.Info(this, "没有注册表信息", "这个程序没有登记卸载信息。"); return; }
            try
            {
                string full = (a.RegHive == "HKLM" ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER") + "\\" + a.RegPath;
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                    k.SetValue("LastKey", full);
                Process.Start("regedit.exe", "/m");
            }
            catch (Exception ex) { Dlg.Info(this, "没有成功", ex.Message); }
        }

        void Modify()
        {
            var a = Sel();
            if (a == null) return;
            try
            {
                string exe, args;
                if (a.IsMsi && a.KeyName.StartsWith("{")) Process.Start("msiexec.exe", "/i " + a.KeyName);
                else if (Util.SplitCommand(a.ModifyPath, out exe, out args)) Process.Start(exe, args);
                else Dlg.Info(this, "不能修改或修复", "这个程序没有提供这项功能。");
            }
            catch (Exception ex) { Dlg.Info(this, "没有成功", ex.Message); }
        }

        void Winget(string args)
        {
            try { Process.Start("cmd.exe", "/k title GeekCleaner - winget & winget " + args); }
            catch (Exception ex) { Dlg.Info(this, "无法启动 winget", ex.Message); }
        }

        void UpdateSelected()
        {
            var a = Sel();
            if (a == null) return;
            if (a.Kind == AppKind.Store) { Process.Start("ms-windows-store://downloadsandupdates"); return; }
            if (a.Kind == AppKind.Portable)
            {
                Dlg.Info(this, "请到官网更新", "绿色软件没有登记信息，不能自动更新。");
                return;
            }
            Winget("upgrade --name \"" + a.Name.Replace("\"", "") + "\"");
        }

        async void RemoveEntry()
        {
            var a = Sel();
            if (a == null) return;
            if (a.RegPath == null) { Dlg.Info(this, "没有注册表信息", "这个程序没有登记卸载信息，列表里显示的是它的文件。"); return; }
            if (!Dlg.Ask(this, "从列表移除「" + a.Name + "」？", "只删除它在“已安装程序”里的登记（先备份），不删除任何文件。", "移除", false)) return;
            var items = new List<LeftoverItem> { new LeftoverItem { Kind = LeftKind.RegKey, Hive = a.RegHive, KeyPath = a.RegPath } };
            var r = await Task.Run(() => Remover.Delete(items, a.Name, null, CancellationToken.None));
            if (r.Failed.Count > 0) Dlg.Info(this, "没有移除", string.Join("\n", r.Failed));
            LoadApps();
        }

        static void RunUninstaller(AppEntry a)
        {
            if (a.IsMsi && a.KeyName.StartsWith("{"))
            {
                Util.RunWait("msiexec.exe", "/x " + a.KeyName, false);
                return;
            }
            string exe, args;
            if (Util.SplitCommand(a.UninstallString, out exe, out args) && File.Exists(Environment.ExpandEnvironmentVariables(exe)))
            {
                var psi = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(exe), args);
                psi.UseShellExecute = true;
                using (var p = Process.Start(psi)) if (p != null) p.WaitForExit();
            }
            else
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + a.UninstallString + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (var p = Process.Start(psi)) p.WaitForExit();
            }
        }

        static bool KeyExists(AppEntry a)
        {
            if (a.RegHive == null || a.RegPath == null) return false;
            try
            {
                using (var bk = LeftoverScanner.OpenHive(a.RegHive))
                using (var k = bk.OpenSubKey(a.RegPath)) return k != null;
            }
            catch { return false; }
        }

        static string NameList(IEnumerable<AppEntry> list)
        {
            var names = list.Select(a => "· " + a.Name).ToList();
            if (names.Count > 10) { int more = names.Count - 8; names = names.Take(8).ToList(); names.Add("· 还有 " + more + " 个"); }
            return string.Join("\n", names);
        }

        /// <summary>
        /// 卸载选中的程序：确认一次 → 运行自带的卸载 → 自动判断是否卸载完 → 列出残留供确认 → 清除 → 复查 → 结果页。
        /// force 时跳过自带的卸载。
        /// </summary>
        async void DoUninstall(bool force)
        {
            var all = SelAll();
            if (all.Count == 0) return;
            if (all.All(a => a.Kind == AppKind.Store)) force = false;     // 商店应用只能由系统移除
            var store = all.Where(a => a.Kind == AppKind.Store).ToList();
            var normal = all.Where(a => a.Kind != AppKind.Store).ToList();
            var core = all.Where(a => a.Importance == 0).ToList();

            string msg = all.Count > 1 ? NameList(all) + "\n\n" : "";
            if (normal.Count == 0) msg += "应用和它的数据会一起移除，不能恢复。";
            else if (force) msg += "不运行自带的卸载程序，直接找出它的文件、注册信息、服务和系统改动。\n清除前会列出来给你确认。";
            else if (normal.All(a => string.IsNullOrWhiteSpace(a.UninstallString))) msg += "没有自带的卸载程序，直接找出它的文件、注册信息、服务和系统改动。\n清除前会列出来给你确认。";
            else msg += "先运行自带的卸载程序，再找出残留。\n清除残留前会列出来给你确认。";
            if (store.Count > 0 && normal.Count > 0) msg += "\n\n商店应用会直接移除，不能恢复：\n" + NameList(store);
            if (normal.Any(a => a.Launcher == "Steam")) msg += force ? "\n\n不会动 Steam 和其他游戏。" : "\n\nSteam 游戏由 Steam 卸载，不会动 Steam 和其他游戏。";
            if (core.Count > 0) msg += "\n\n注意，这些不建议删：\n" + NameList(core) + "\n" + core[0].ImportanceWhy + "。";
            string title = (force ? "强制删除" : "卸载") + (all.Count > 1 ? " " + all.Count + " 个程序？" : "「" + all[0].Name + "」？");
            if (!Dlg.Ask(this, title, msg, force ? "查找并列出" : normal.Count == 0 ? "永久移除" : "卸载", core.Count > 0 || store.Count > 0)) return;
            if (!ConfirmPlatforms(normal)) return;
            CloseResult();

            // ---- 商店应用：直接交给系统卸载 ----
            var problems = new List<KeyValuePair<AppEntry, string>>();
            for (int i = 0; i < store.Count; i++)
            {
                AppEntry a = store[i];
                SetBusy(true, "正在卸载 " + a.Name + (store.Count > 1 ? "（" + (i + 1) + "/" + store.Count + "）" : ""));
                int code = await Task.Run(() => Util.RunWait("powershell.exe",
                    "-NoProfile -NonInteractive -Command \"Remove-AppxPackage -Package '" + a.PackageFullName + "'\"", true));
                if (code != 0) problems.Add(new KeyValuePair<AppEntry, string>(a, "商店应用卸载失败"));
            }
            if (normal.Count == 0)
            {
                SetBusy(false, "");
                if (problems.Count > 0) Dlg.Info(this, "有应用没有卸载", string.Join("\n", problems.Select(p => p.Key.Name)));
                LoadApps();
                return;
            }

            // 卸载前先记录信息（卸载后注册表项就没了）
            var jobs = normal.Select(a => Tuple.Create(a, new LeftoverScanner(a))).ToList();
            SetBusy(true, "正在查找隐藏组件…");
            try
            {
                CancellationToken tp = cts.Token;
                foreach (var j in jobs) await Task.Run(() => j.Item2.Prepare(Report, tp));
            }
            catch (OperationCanceledException) { SetBusy(false, "已取消"); return; }
            catch (Exception ex) { SetBusy(false, "没有完成：" + ex.Message); return; }
            SetBusy(false, "");

            if (!force)
            {
                var withUn = normal.Where(a => !string.IsNullOrWhiteSpace(a.UninstallString)).ToList();
                for (int i = 0; i < withUn.Count; i++)
                {
                    AppEntry a = withUn[i];
                    SetBusy(true, "请在弹出的窗口里完成卸载：" + a.Name + (withUn.Count > 1 ? "（" + (i + 1) + "/" + withUn.Count + "）" : ""));
                    try { await Task.Run(() => RunUninstaller(a)); }
                    catch (Exception ex) { problems.Add(new KeyValuePair<AppEntry, string>(a, "卸载程序无法运行：" + ex.Message)); }
                    // 很多卸载程序会把自己复制到临时目录再运行，原进程立刻退出：等登记信息消失
                    for (int t = 0; t < 20 && !cts.IsCancellationRequested && KeyExists(a); t++) await Task.Delay(500);
                    if (cts.IsCancellationRequested) break;
                }
                bool stop = cts.IsCancellationRequested;
                SetBusy(false, "");
                if (stop) { LoadApps(); return; }
                while (true)
                {
                    var still = normal.Where(KeyExists).ToList();
                    if (still.Count == 0) break;
                    bool multi = jobs.Count > still.Count;
                    var broken = problems.Where(p => still.Contains(p.Key)).ToList();
                    int k = Dlg.Choose(this, "还没有卸载完", NameList(still) + (broken.Count > 0 ? "\n\n" + broken[0].Value + "\n可以强制清除。" : "\n\n卸载窗口还开着的话，完成后点「继续」。\n自带的卸载不起作用时，可以强制清除。"), false,
                        multi ? "跳过它们" : "停止", "强制清除", "继续");
                    if (k < 0 || k == 0 && !multi) { LoadApps(); return; }
                    if (k == 0) { jobs = jobs.Where(j => !still.Contains(j.Item1)).ToList(); break; }
                    if (k == 1) break;
                }
            }

            ClearLeft(jobs, problems, force);
        }

        List<Tuple<AppEntry, LeftoverScanner>> keptJobs;     // 卸载后没有清除残留的程序

        /// <summary>接着清除上次留下的残留（关闭软件前有效）。</summary>
        void ResumeClear()
        {
            if (isBusy) return;
            if (keptJobs == null) { Dlg.Info(this, "没有留下的内容", "卸载后没有清除的残留，可以从这里接着清除。"); return; }
            CloseResult();
            ClearLeft(keptJobs, new List<KeyValuePair<AppEntry, string>>(), false);
        }

        /// <summary>逐个深度扫描残留 → 列出供确认 → 清除 → 复查 → 结果页。</summary>
        async void ClearLeft(List<Tuple<AppEntry, LeftoverScanner>> jobs, List<KeyValuePair<AppEntry, string>> problems, bool force)
        {
            SetBusy(true, "正在查找残留…");
            var found = new List<LeftoverItem>();
            var blocked = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                CancellationToken tk = cts.Token;
                foreach (var job in jobs)
                {
                    string prefix = jobs.Count > 1 ? job.Item1.Name + "：" : "";
                    var part = await Task.Run(() => job.Item2.Scan(s => Report(prefix + s), tk));
                    blocked.AddRange(job.Item2.Blocked);
                    foreach (var it in part)
                    {
                        if (!seen.Add(it.Display)) continue;
                        it.Owner = job.Item1.Name;
                        found.Add(it);
                    }
                }
            }
            catch (OperationCanceledException) { SetBusy(false, ""); LoadApps(); status.Text = "已取消"; return; }
            catch (Exception ex) { SetBusy(false, "查找残留时出错：" + ex.Message); return; }
            SetBusy(false, "");

            string name = jobs.Count == 1 ? jobs[0].Item1.Name : jobs.Count + " 个程序";
            var cr = new ClearResult { Name = name, RanOwn = !force && jobs.Any(j => !string.IsNullOrWhiteSpace(j.Item1.UninstallString)), Jobs = jobs.Select(j => j.Item2).ToList() };
            cr.Left.AddRange(problems.Where(p => p.Key.Kind == AppKind.Store || KeyExists(p.Key) && !force).Select(p => new[] { p.Key.Name, p.Value }));
            foreach (var j in jobs) if (j.Item1.KeptDir != null && Directory.Exists(j.Item1.KeptDir)) { cr.Kept++; cr.KeptNames.Add(j.Item1.KeptDir + "（里面有游戏库，没有动）"); }
            keptJobs = null;
            if (found.Count == 0) { ShowResult(cr); LoadApps(); return; }
            List<LeftoverItem> sel;
            using (var f = new LeftoverForm(name, found, blocked))
            {
                while (f.ShowDialog(this) != DialogResult.OK)
                {
                    if (jobs.All(j => KeyExists(j.Item1))) { LoadApps(); return; }     // 程序还在列表里，随时可以再来
                    if (Dlg.Choose(this, "「" + name + "」还留着 " + found.Count + " 项", "程序已经卸载，但这些内容还在电脑上。\n关闭软件前，可以从应用页的「更多 → 继续清除留下的内容」接着清除。", false, "先留着", "回到清单") == 1) continue;
                    keptJobs = jobs;
                    LoadApps();
                    return;
                }
                sel = f.Selected;
            }
            SetBusy(true, "正在清除…");
            CancellationToken td = cts.Token;
            var r = await Task.Run(() => Remover.Delete(sel, name, Report, td));

            // 清完重新扫一遍：结论以复查为准，不以“删除命令执行过”为准
            var chosen = new HashSet<string>(sel.Select(i => i.Display), StringComparer.OrdinalIgnoreCase);
            var before = new HashSet<string>(found.Select(i => i.Display), StringComparer.OrdinalIgnoreCase);
            var left = new List<LeftoverItem>();
            if (!r.Canceled)
            {
                SetBusy(true, "正在复查…");
                try
                {
                    CancellationToken tk2 = cts.Token;
                    foreach (var job in jobs)
                    {
                        var again = await Task.Run(() => job.Item2.Scan(s => Report("复查：" + s), tk2));
                        left.AddRange(again.Where(i => chosen.Contains(i.Display) || !before.Contains(i.Display)));
                    }
                }
                catch (OperationCanceledException) { cr.Unchecked = true; }
                catch (Exception ex) { cr.Left.Add(new[] { "复查没有完成", ex.Message }); }
            }
            SetBusy(false, "");
            left = left.GroupBy(i => i.Display, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            Remover.RememberPending(name, left);
            cr.Canceled = r.Canceled;
            if (r.Batch != null) cr.Batches.Add(r.Batch);
            cr.Left.AddRange(left.Select(i => new[] { i.Display, r.Reasons.ContainsKey(i.Display) ? r.Reasons[i.Display] : chosen.Contains(i.Display) ? "清除后又出现了，可能有组件在恢复它；请重启后再清一次" : "清除过程中新出现的，请再清除一次" }));
            // 复查扫不到、但清除时报告过问题的，也如实列出
            foreach (var kv in r.Reasons) if (!left.Any(i => i.Display == kv.Key)) cr.Left.Add(new[] { kv.Key, kv.Value });
            var bad = new HashSet<string>(left.Select(i => i.Display).Concat(r.Reasons.Keys), StringComparer.OrdinalIgnoreCase);
            cr.Done = r.Canceled ? sel.Take(0).ToList() : sel.Where(i => !bad.Contains(i.Display)).ToList();
            cr.DoneCount = r.Canceled ? r.Done : cr.Done.Count;
            var rest = found.Where(i => !chosen.Contains(i.Display)).ToList();
            cr.Ask = rest.Where(i => i.Warn.Length > 0).ToList();
            cr.Kept += rest.Count - cr.Ask.Count;
            cr.KeptNames.AddRange(rest.Where(i => i.Warn.Length == 0).Select(i => i.FsPath != null ? NameOf(i.FsPath) : i.ValueName != null && i.ValueName.Length > 0 ? i.ValueName : NameOf(i.KeyPath ?? i.Display)));
            ShowResult(cr);
            LoadApps();
        }

        /// <summary>游戏平台：卸载前列出它管理的游戏。返回 false 表示用户取消。</summary>
        bool ConfirmPlatforms(List<AppEntry> all)
        {
            foreach (var a in all)
            {
                bool steam = string.Equals(LeftoverScanner.CleanName(a.Name), "Steam", StringComparison.OrdinalIgnoreCase);
                if (!steam && (a.InstallLocation == null || !Guard.IsLauncherRoot(a.InstallLocation))) continue;
                var games = apps.Where(g => g != a && ((steam && g.Launcher == "Steam") || (a.InstallLocation != null && g.InstallLocation != null && Util.IsUnder(g.InstallLocation, a.InstallLocation)))).ToList();
                if (games.Count == 0) continue;
                if (!Dlg.Ask(this, "「" + a.Name + "」管理着 " + games.Count + " 个游戏", "共 " + Util.FormatSize(games.Sum(g => Math.Max(0, g.Size))) + "：\n" + NameList(games.OrderByDescending(g => g.Size)) +
                        "\n\n卸载后这些游戏无法启动，它自带的卸载程序还可能把游戏一起删掉。", "仍然卸载", true)) return false;
            }
            return true;
        }

        /// <summary>上次清除有项目要等重启：重启后第一次打开时报告结果。</summary>
        async void ReportRecheck()
        {
            string name = "";
            var left = await Task.Run(() => Remover.Recheck(out name));
            if (left == null) return;
            if (left.Count == 0) Dlg.Info(this, "「" + name + "」已清干净", "重启后重新检查，没有发现残留。");
            else Dlg.Info(this, "「" + name + "」还剩 " + left.Count + " 项", string.Join("\n", left.Take(12)) + "\n\n它们可能受驱动保护。可以进入 Windows 安全模式，再用 GeekCleaner 清除一次。");
        }

        // =====================================================================
        //  清除结果
        // =====================================================================

        readonly ResultView resView = new ResultView();
        PageHead resHead;
        Btn resUndo;
        ClearResult result;

        void BuildResult()
        {
            resHead = new PageHead("", "");
            var ok = resOk = Action("完成", null, 1, delegate { CloseResult(); }, null);
            resUndo = Action("全部恢复", null, 0, delegate { UndoResult(); }, null);
            resHead.Buttons(ok, resUndo);
            resView.Keep = delegate(LeftoverItem it) { result.Ask.Remove(it); result.Kept++; ShowResult(result); };
            resView.Remove = RemoveAsked;
            resView.Erase = EraseResult;
            pageResult.Controls.Add(resView);
            pageResult.Controls.Add(resHead);
        }

        Btn resOk;

        void ShowResult(ClearResult r)
        {
            result = r;
            resHead.AccentColor = r.Left.Count > 0 || r.Canceled ? Theme.Warn : Theme.Accent;
            if (r.Canceled) resHead.Set("已中止，清除了", r.DoneCount + " 项", "「" + r.Name + "」的其余内容没有改动。");
            else if (r.Left.Count > 0) resHead.Set("还剩", r.Left.Count + " 项", "「" + r.Name + "」已清除 " + r.DoneCount + " 项，剩下的见下面的原因。");
            else if (r.Unchecked) resHead.Set("已清除", r.DoneCount + " 项", "「" + r.Name + "」的复查被取消，还不能确定是否清干净。");
            else if (r.Ask.Count > 0) resHead.Set("已清除", r.DoneCount + " 项", "「" + r.Name + "」还有 " + r.Ask.Count + " 项要你决定。");
            else if (r.Kept > 0) resHead.Set("已清除", r.DoneCount + " 项", "「" + r.Name + "」保留了 " + r.Kept + " 项" + (r.KeptNames.Count > 0 ? "：" + string.Join("、", r.KeptNames.Take(2)) + (r.KeptNames.Count > 2 ? " 等" : "") : "") + "。");
            else resHead.Set("已清干净", "", "「" + r.Name + "」" + (r.DoneCount > 0 ? "清除了 " + r.DoneCount + " 项，" : "") + "重新检查后没有发现残留。");
            resHead.Toggle(resUndo, r.Batches.Count > 0 && !r.Erased);
            resView.Data = r;
            resView.Rebuild();
            if (side.Selected != PApps) side.Selected = PApps;
            ShowPage(PApps);
            resOk.Focus();
        }

        void CloseResult()
        {
            if (result == null) return;
            result = null;
            if (side.Selected == PApps) { ShowPage(PApps); lv.Focus(); }
        }

        async void RemoveAsked(LeftoverItem it)
        {
            if (isBusy) return;
            var r0 = result;
            SetBusy(true, "正在清除…");
            CancellationToken tk = cts.Token;
            var r = await Task.Run(() => Remover.Delete(new List<LeftoverItem> { it }, r0.Name + " 的" + it.TypeText, Report, tk));
            SetBusy(false, "");
            r0.Ask.Remove(it);
            if (r.Batch != null) { r0.Batches.Add(r.Batch); r0.Erased = false; }     // 抹除之后又清除的，有新的备份
            if (r.Reasons.Count > 0 || r.Canceled) r0.Left.Add(new[] { it.Display, r.Reasons.Values.FirstOrDefault() ?? "已取消" });
            else { r0.Done.Add(it); r0.DoneCount++; }
            ShowResult(r0);
        }

        async void UndoResult()
        {
            var r = result;
            if (!Dlg.Ask(this, "恢复「" + r.Name + "」？", "把清除的文件、注册信息和系统改动全部放回原处。", "全部恢复", false)) return;
            SetBusy(true, "正在恢复…");
            var failed = await Task.Run(() =>
            {
                var all = Quarantine.List();
                return Enumerable.Reverse(r.Batches).SelectMany(n => { var b = all.FirstOrDefault(x => x.Name == n); return b == null ? new List<string>() : Quarantine.Restore(b, true, null); }).ToList();
            });
            SetBusy(false, "");
            scanStale = true;
            CloseResult();
            if (failed.Count > 0) Dlg.Info(this, "有 " + failed.Count + " 项没有恢复", string.Join("\n", failed.Take(15)));
            LoadApps();
            if (failed.Count == 0) Dlg.Info(this, "已恢复", "「" + r.Name + (r.RanOwn ? "」的残留已放回原处。它自带的卸载程序删掉的文件不在其中，还要用的话请重新安装。" : "」已放回原处。") + (r.Done.Any(i => i.Kind == LeftKind.Service) ? "其中的系统服务重启后生效。" : ""));
        }

        async void EraseResult()
        {
            var r = result;
            if (isBusy || !Dlg.Ask(this, "永久抹除「" + r.Name + "」？", "备份的文件和注册信息会一起删除，之后不能恢复。\n建议先确认电脑和其他程序都正常。", "永久抹除", true)) return;
            SetBusy(true, "正在抹除…");
            await Task.Run(() => { foreach (var b in Quarantine.List().Where(b => r.Batches.Contains(b.Name)).ToList()) Quarantine.Erase(b); });
            SetBusy(false, "");
            r.Erased = true;
            ShowResult(r);
        }

#if SELFTEST
        // =====================================================================
        //  开发用：自动截图
        // =====================================================================

        static void Shot(Form f, string file)
        {
            if (f.WindowState != FormWindowState.Normal) f.WindowState = FormWindowState.Normal;
            if (f.Width < 800) f.Size = new Size(1316, 839);
            f.PerformLayout();
            f.Refresh();
            Rectangle r = f.Bounds;
            using (var bmp = new Bitmap(r.Width, r.Height))
            {
                // 先让窗口自己画进位图（屏幕关闭或锁屏时也能截），失败再退回抓屏
                bool ok = false;
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try { ok = PrintWindow(f.Handle, hdc, 2); } finally { g.ReleaseHdc(hdc); }
                    if (!ok) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                }
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        async void RunShots()
        {
            await Task.Delay(500);
            while (isBusy || pc == null) await Task.Delay(300);
            RunScan();
            while (scanning || !apps.All(a => a.DetailsLoaded)) await Task.Delay(500);
            string[] names = { "home", "apps", "junk", "disk", "org", "startup", "assoc", "quarantine" };
            for (int i = 0; i < names.Length; i++)
            {
                Go(i);
                if (i == PApps && lv.Items.Count > 2) lv.Items[2].Selected = true;
                await Task.Delay(2500);
                Shot(this, Path.Combine(ShotDir, names[i] + ".png"));
            }
            Close();
        }
#else
        void RunShots() { }
#endif
    }
}
