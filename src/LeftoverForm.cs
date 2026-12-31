using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>列出扫描到的残留项，让用户勾选确认后再删除。</summary>
    class LeftoverForm : Form
    {
        readonly DarkList lv = new DarkList();
        readonly Label sum = new Label();
        Btn del;
        readonly List<LeftoverItem> items;
        public List<LeftoverItem> Selected = new List<LeftoverItem>();

        static int Order(LeftKind k)
        {
            switch (k)
            {
                case LeftKind.Dir: return 0;
                case LeftKind.File: return 1;
                case LeftKind.Service: case LeftKind.Wmi: return 2;
                case LeftKind.Task: return 3;
                case LeftKind.Proxy: case LeftKind.Hosts: case LeftKind.LinkArgs: case LeftKind.Cert: return 4;
                case LeftKind.RegKey: return 5;
                default: return 6;
            }
        }

        public LeftoverForm(string appName, List<LeftoverItem> found, List<string> blocked, string core, bool still, bool many)
        {
            // core：不建议删的程序。一项都不预先勾选，警告留在清单上，不会一路点确定就删掉
            if (core != null) foreach (var i in found) i.Checked = false;
            items = found.OrderBy(i => i.Warn.Length > 0 ? 0 : 1).ThenBy(i => i.Group).ThenBy(i => Order(i.Kind)).ToList();
            Text = L.T("清除残留");
            Font = Theme.Ui;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Theme.S(1040), Theme.S(640));
            MinimumSize = new Size(Theme.S(760), Theme.S(420));
            MinimizeBox = false;
            ShowInTaskbar = false;
            HandleCreated += delegate { Theme.DarkTitle(this); };

            var head = new Panel { Dock = DockStyle.Top, Height = Theme.S(92), BackColor = Theme.Bg };
            int warnCount = items.Count(i => i.Warn.Length > 0);
            head.Controls.Add(new Label { Text = L.F(still ? L.T("「{0}」：找到 {1} 项") : L.T("「{0}」留下了 {1} 项"), appName, items.Count), Font = Theme.Title, AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
                Bounds = new Rectangle(Theme.S(24), Theme.S(16), Theme.S(980), Theme.S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right });
            var sub = new Label
            {
                Text = core != null ? L.F("不建议删「{0}」：{1}。没有替你勾选。", core.Split('\n')[0], core.Split('\n')[1]) : L.F("已勾选的都属于它，可以放心清除，{0} 天内能恢复。{1}{2}", Quarantine.RetainDays, (warnCount > 0 ? L.F("有 {0} 项拿不准，没有勾选，请看说明。", warnCount) : ""), (blocked != null && blocked.Count > 0 ? L.F("已避开 {0} 个受保护的位置。", blocked.Count) : "")),
                ForeColor = core != null ? Theme.Danger : Theme.Sub, AutoSize = true, Location = new Point(Theme.S(26), Theme.S(56))
            };
            head.Controls.Add(sub);
            if (blocked != null && blocked.Count > 0) new ToolTip().SetToolTip(sub, string.Join("\r\n", blocked));

            lv.Dock = DockStyle.Fill;
            lv.RowHeight(Theme.S(46));
            lv.Columns.Add(L.T("项目"), Theme.S(520));
            lv.Columns.Add(L.T("类型"), Theme.S(100));
            lv.Columns.Add(L.T("大小"), Theme.S(90), HorizontalAlignment.Right);
            lv.FillColumn = 0;
            lv.HeaderGetter = li => li.Tag as string;
            lv.CheckGetter = li => { var it = li.Tag as LeftoverItem; return it != null && it.Checked; };
            lv.CheckToggle = li => { var it = li.Tag as LeftoverItem; if (it != null) { it.Checked = !it.Checked; UpdateSum(); } };
            lv.SubGetter = li => { var it = li.Tag as LeftoverItem; return it == null ? null : (many && it.Owner != null ? it.Owner + "  ·  " : "") + (it.Warn.Length > 0 ? it.Warn : it.Detail); };
            lv.SubColor = li => { var it = li.Tag as LeftoverItem; return it != null && it.Warn.Length > 0 ? Theme.Warn : Theme.Sub; };
            lv.BeginUpdate();
            int last = -2;
            foreach (var it in items)
            {
                int grp = it.Warn.Length > 0 ? -1 : it.Group;
                if (grp != last) { last = grp; lv.Items.Add(new ListViewItem(new[] { "", "", "" }) { Tag = grp < 0 ? L.T("拿不准的") : LeftoverItem.GroupNames[grp] }); }
                lv.Items.Add(new ListViewItem(new[] { it.Display, it.TypeText, it.Size >= 0 ? Util.FormatSize(it.Size) : "" }) { Tag = it });
            }
            lv.EndUpdate();
            var wrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(24), 0, Theme.S(16), 0), BackColor = Theme.Bg };
            wrap.Controls.Add(lv);

            var foot = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(64), BackColor = Theme.Bg };
            var bAll = new Btn(L.T("选中推荐项"), null, 0);
            var bNone = new Btn(L.T("全不选"), null, 0);
            var bDel = new Btn(L.T("清除"), null, core != null ? 2 : 1);
            var bCancel = new Btn(L.T("取消"), null, 0);
            int y = Theme.S(15);
            bAll.Location = new Point(Theme.S(24), y);
            bAll.Visible = core == null;     // 不建议删的程序没有“推荐”，只能逐项勾
            if (core != null) bAll.Width = -Theme.S(8);
            bNone.Location = new Point(bAll.Right + Theme.S(8), y);
            sum.AutoSize = true;
            sum.ForeColor = Theme.Sub;
            sum.Location = new Point(bNone.Right + Theme.S(16), y + Theme.S(8));
            bDel.Location = new Point(foot.Width - bDel.Width - Theme.S(24), y);
            bDel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bCancel.Location = new Point(bDel.Left - bCancel.Width - Theme.S(8), y);
            bCancel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            foot.Controls.AddRange(new Control[] { bAll, bNone, sum, bCancel, bDel });

            bAll.Click += delegate { SetAll(true); };
            bNone.Click += delegate { SetAll(false); };
            bCancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            KeyPreview = true;
            KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };
            del = bDel;
            bDel.Click += delegate
            {
                Selected = items.Where(i => i.Checked).ToList();
                if (Selected.Count == 0) return;
                if (core != null && !Dlg.Ask(this, L.F("真的要清除「{0}」？", core.Split('\n')[0]), L.F("{0}。\n选中的 {1} 项清除后，相关功能可能不能用。{2} 天内可以恢复。", core.Split('\n')[1], Selected.Count, Quarantine.RetainDays), L.T("清除"), true)) return;
                // 列表本身就是确认；只有量特别大时再问一次
                long bytes = Selected.Where(i => i.Kind == LeftKind.Dir || i.Kind == LeftKind.File).Sum(i => Math.Max(0, i.Size));
                if (bytes >= 50L << 30 && !Dlg.Ask(this, L.F("要清除的文件有 {0}，确定吗？", Util.FormatSize(bytes)),
                        L.F("{0}\n\n请确认里面没有游戏库或你自己的数据。", string.Join("\n", Selected.Where(i => i.Size > 0).OrderByDescending(i => i.Size).Take(6).Select(i => L.F("· {0}　{1}", i.FsPath, Util.FormatSize(i.Size))).ToArray())), L.T("清除"), true)) return;
                DialogResult = DialogResult.OK;
            };

            Controls.Add(wrap);
            Controls.Add(head);
            Controls.Add(foot);
            UpdateSum();
            Shown += delegate { lv.Fit(); };
        }

        void SetAll(bool v)
        {
            foreach (var i in items) if (!v) i.Checked = false; else if (i.Warn.Length == 0) i.Checked = true;   // 需要确认的项目只能逐个勾选；已经勾上的不动
            lv.Invalidate();
            UpdateSum();
        }

        void UpdateSum()
        {
            var fs = items.Where(i => i.Checked && (i.Kind == LeftKind.Dir || i.Kind == LeftKind.File) && i.FsPath != null).ToList();
            long b = fs.Where(i => !fs.Any(p => p != i && Util.IsUnder(i.FsPath, p.FsPath) && p.FsPath.Length < i.FsPath.Length)).Sum(i => Math.Max(0, i.Size));     // 父子文件夹都在清单里时只算一次
            int n = items.Count(i => i.Checked);
            sum.Text = L.F("已选 {0} / {1}{2}", n, items.Count, (b > 0 ? L.F("，文件 {0}", Util.FormatSize(b)) : ""));
            if (del != null) del.Enabled = n > 0;
        }
    }

    /// <summary>一次清除的结果，供结果页显示。</summary>
    class ClearResult
    {
        public string Name = "";
        public int DoneCount, Kept, Apps;
        public bool Canceled, Unchecked, Erased, RanOwn, Counted;     // RanOwn：运行过程序自带的卸载
        public List<string> KeptNames = new List<string>();
        public List<LeftoverItem> Done = new List<LeftoverItem>(), Ask = new List<LeftoverItem>();     // Ask：需要用户决定的
        public List<string[]> Left = new List<string[]>();          // { 没清掉的, 原因 }
        public List<string> Batches = new List<string>();           // 隔离批次，用于恢复和抹除
        public List<LeftoverScanner> Jobs = new List<LeftoverScanner>();
    }

    /// <summary>结果页内容：四类数量、没清掉的、要用户决定的、清除了什么。</summary>
    class ResultView : Canvas
    {
        public ClearResult Data;
        public Action<LeftoverItem> Keep, Remove;
        public Action Erase;
        bool all;
        ClearResult shown;

        /// <summary>开始菜单的使用记录，名称是编码过的，不直接显示。</summary>
        static bool Used(LeftoverItem it) { return it.Kind == LeftKind.RegValue && (it.KeyPath ?? "").IndexOf("\\UserAssist\\", StringComparison.OrdinalIgnoreCase) >= 0; }

        static string Short(LeftoverItem it)
        {
            if (Used(it)) return L.T("使用记录");
            string s = it.Kind == LeftKind.RegValue ? (it.ValueName == "" ? L.T("(默认)") : it.ValueName) : it.Kind == LeftKind.RegKey ? it.KeyPath : it.FsPath ?? it.ValueName ?? "";
            int i = it.Kind == LeftKind.RegValue ? -1 : s.TrimEnd('\\').LastIndexOf('\\');
            return i >= 0 ? s.Substring(i + 1) : s;
        }

        protected override int Arrange(Graphics g)
        {
            if (Data == null) return 0;
            if (shown != Data) { shown = Data; all = false; }
            if (g != null) g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int x = S(28), w = Theme.ClientWidth(this) - S(56), y = S(4);

            if (Data.Done.Count > 0)
            {
                int gw = (w - 3 * S(12)) / 4;
                for (int i = 0; i < 4; i++)
                {
                    int gx = x + i * (gw + S(12)), n = Data.Done.Count(d => d.Group == i);
                    if (g != null) Theme.FillRound(g, Theme.Panel, new RectangleF(gx, y, gw, S(58)), S(10));
                    Txt(g, n.ToString(), Theme.Title, n > 0 ? Theme.Text : Theme.Sub, gx + S(16), y + S(12), S(60), S(34));
                    TxtR(g, LeftoverItem.GroupNames[i], Theme.Ui, Theme.Sub, gx + gw - S(16), y, gw - S(80), S(58));
                }
                y += S(58) + S(22);
            }
            if (Data.Left.Count > 0)
            {
                Txt(g, L.T("没有清掉的"), Theme.UiBold, Theme.Warn, x, y, w, S(24));
                y += S(28);
                foreach (var l in Data.Left.Take(30)) y = Row(g, x, y, w, l[0], l[1], Theme.Warn);
                y += S(20);
            }
            if (Data.Ask.Count > 0)
            {
                Txt(g, L.T("要你决定的"), Theme.UiBold, Theme.Text, x, y, w, S(24));
                y += S(28);
                foreach (var a in Data.Ask.Take(30))
                {
                    var it = a;
                    Line(g, x, y, w);
                    int right = x + w;
                    right -= Button(g, it.Kind == LeftKind.Proxy ? L.T("改回直连") : L.T("清除"), 0, right, y + S(26), delegate { Remove(it); }) + S(8);
                    right -= Button(g, L.T("保留"), 0, right, y + S(26), delegate { Keep(it); }) + S(12);
                    Txt(g, Short(it), Theme.Ui, Theme.Text, x, y + S(7), right - x, S(20));
                    Txt(g, it.Warn + "  ·  " + it.TypeText + (it.Size > 0 ? L.F("，{0}", Util.FormatSize(it.Size)) : ""), Theme.Small, Theme.Warn, x, y + S(27), right - x, S(18));
                    y += S(52);
                }
                y += S(20);
            }
            if (Data.Done.Count > 0)
            {
                Txt(g, L.T("清除了什么"), Theme.UiBold, Theme.Text, x, y, w, S(24));
                if (Data.Done.Count > 6) Button(g, all ? L.T("收起") : L.T("全部显示"), 0, x + w, y + S(12), delegate { all = !all; Rebuild(); });
                y += S(30);
                foreach (var d in Data.Done.OrderBy(d => d.Group).Take(all ? 400 : 6)) y = Row(g, x, y, w, Short(d), d.TypeText + "  ·  " + (Used(d) ? L.T("Windows 记下的打开次数") : d.Display) + (d.Detail.Length > 0 ? "  ·  " + d.Detail : ""), Theme.Sub);
                if (all && Data.Done.Count > 400) { Txt(g, L.F("还有 {0} 项没有显示", (Data.Done.Count - 400)), Theme.Small, Theme.Sub, x, y, w, S(26)); y += S(26); }
                y += S(16);
            }
            if (Data.Batches.Count > 0)
            {
                Line(g, x, y, w);
                y += S(8);
                int bw = Data.Erased ? 0 : Button(g, L.T("现在永久抹除"), 0, x + w, y + S(18), Erase);
                Txt(g, Data.Erased ? L.T("已永久抹除，没有留下备份。") : L.F("备份{0}{1} 天后自动删除。在此之前可以全部恢复{2}。", (Data.Done.Sum(d => Math.Max(0, d.Size)) >= 1 << 20 ? L.F("占用 {0}，", Util.FormatSize(Data.Done.Sum(d => Math.Max(0, d.Size)))) : " "), Quarantine.RetainDays, Data.RanOwn ? L.T("（自带卸载程序删掉的除外）") : ""), Theme.Ui, Theme.Sub, x, y, w - bw - S(12), S(36));
                y += S(44);
            }
            return y + S(12);
        }

        static int Row(Graphics g, int x, int y, int w, string a, string b, Color tone)
        {
            Line(g, x, y, w);
            Txt(g, a, Theme.Ui, Theme.Text, x, y + S(6), w, S(20));
            Txt(g, b, Theme.Small, tone, x, y + S(25), w, S(18));
            return y + S(48);
        }
    }
}
