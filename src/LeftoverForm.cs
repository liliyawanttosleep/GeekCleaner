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

        public LeftoverForm(string appName, List<LeftoverItem> found, List<string> blocked)
        {
            items = found.OrderBy(i => i.Warn.Length > 0 ? 0 : 1).ThenBy(i => i.Group).ThenBy(i => Order(i.Kind)).ToList();
            Text = "残留清理 - " + appName;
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
            var title = new Label
            {
                Text = "发现 " + items.Count + " 个与 “" + appName + "” 关联的残留项",
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = Theme.Text, AutoSize = true, Location = new Point(Theme.S(24), Theme.S(18))
            };
            var sub = new Label
            {
                Text = "请检查并取消勾选想保留的项目。全部先备份再清除，" + Quarantine.RetainDays + " 天内可在「隔离区」一键恢复。",
                ForeColor = Theme.Sub, AutoSize = true, Location = new Point(Theme.S(26), Theme.S(54))
            };
            head.Controls.Add(title);
            head.Controls.Add(sub);
            int warnCount = items.Count(i => i.Warn.Length > 0);
            if ((blocked != null && blocked.Count > 0) || warnCount > 0)
            {
                head.Height = Theme.S(118);
                string t = "";
                if (warnCount > 0) t += "⚠ " + warnCount + " 项需要你确认（说明以「请确认」开头，默认未勾选）。";
                if (blocked != null && blocked.Count > 0)
                    t += (t.Length > 0 ? "   " : "") + "已自动排除 " + blocked.Count + " 个受保护位置（平台目录、装着其他程序的目录等）：" +
                         string.Join("；", blocked.Take(3)) + (blocked.Count > 3 ? " …" : "");
                var warn = new Label { Text = t, ForeColor = Theme.Warn, AutoSize = false, AutoEllipsis = true,
                    Location = new Point(Theme.S(26), Theme.S(80)), Size = new Size(Theme.S(990), Theme.S(24)),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                head.Controls.Add(warn);
                if (blocked != null && blocked.Count > 0)
                {
                    var tt = new ToolTip();
                    tt.SetToolTip(warn, string.Join("\r\n", blocked));
                }
            }

            lv.Dock = DockStyle.Fill;
            lv.Columns.Add("项目", Theme.S(520));
            lv.Columns.Add("类型", Theme.S(96));
            lv.Columns.Add("大小", Theme.S(90), HorizontalAlignment.Right);
            lv.Columns.Add("说明", Theme.S(300));
            lv.FillColumn = 0;
            lv.CheckGetter = li => ((LeftoverItem)li.Tag).Checked;
            lv.CheckToggle = li => { var it = (LeftoverItem)li.Tag; it.Checked = !it.Checked; UpdateSum(); };
            lv.PillColor = (li, col) =>
            {
                if (col == 3 && ((LeftoverItem)li.Tag).Warn.Length > 0) return Theme.Warn;
                if (col != 1) return Color.Empty;
                LeftKind k = ((LeftoverItem)li.Tag).Kind;
                return (k == LeftKind.RegKey || k == LeftKind.RegValue) ? Theme.Violet
                     : (k == LeftKind.Dir || k == LeftKind.File) ? Theme.Accent2 : Theme.Warn;
            };
            lv.BeginUpdate();
            foreach (var it in items)
            {
                var li = new ListViewItem(new[] { it.Display, it.TypeText, it.Size >= 0 ? Util.FormatSize(it.Size) : "",
                    it.Warn.Length > 0 ? "请确认：" + it.Warn : it.Detail });
                li.Tag = it;
                lv.Items.Add(li);
            }
            lv.EndUpdate();
            var wrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(24), 0, Theme.S(16), 0), BackColor = Theme.Bg };
            wrap.Controls.Add(lv);

            var foot = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(64), BackColor = Theme.Bg };
            var bAll = new Btn("全选", null, 0);
            var bNone = new Btn("全不选", null, 0);
            var bDel = new Btn("清除选中项", "", 1);
            var bCancel = new Btn("取消", null, 0);
            int y = Theme.S(15);
            bAll.Location = new Point(Theme.S(24), y);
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
            bDel.Click += delegate
            {
                Selected = items.Where(i => i.Checked).ToList();
                if (Selected.Count == 0) { MessageBox.Show(this, "没有勾选任何项目。", Text); return; }
                var fs = Selected.Where(i => i.Kind == LeftKind.Dir || i.Kind == LeftKind.File).ToList();
                long bytes = fs.Sum(i => Math.Max(0, i.Size));
                string m = "确定清除选中的 " + Selected.Count + " 个项目吗？";
                if (fs.Count > 0)
                {
                    m += "\r\n\r\n其中文件 / 文件夹 " + fs.Count + " 个，共 " + Util.FormatSize(bytes) + "：";
                    foreach (var f in fs.OrderByDescending(i => i.Size).Take(6))
                        m += "\r\n  • " + f.FsPath + "  (" + Util.FormatSize(Math.Max(0, f.Size)) + ")";
                    if (fs.Count > 6) m += "\r\n  …";
                    m += "\r\n\r\n它们会先移入隔离区，" + Quarantine.RetainDays + " 天内可在「隔离区」里恢复，之后自动永久删除。";
                }
                if (bytes >= 50L << 30) m += "\r\n\r\n⚠ 要删除的文件超过 50 GB，请再次确认里面没有游戏库或你的其他数据！";
                if (MessageBox.Show(this, m, "确认清除",
                        MessageBoxButtons.YesNo, bytes >= 50L << 30 ? MessageBoxIcon.Exclamation : MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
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
            foreach (var i in items) i.Checked = v && i.Warn.Length == 0;   // 需要确认的项目只能逐个勾选
            lv.Invalidate();
            UpdateSum();
        }

        void UpdateSum()
        {
            long b = items.Where(i => i.Checked && (i.Kind == LeftKind.Dir || i.Kind == LeftKind.File)).Sum(i => Math.Max(0, i.Size));
            sum.Text = "已选 " + items.Count(i => i.Checked) + " / " + items.Count + " 项" + (b > 0 ? "，文件约 " + Util.FormatSize(b) : "");
        }
    }

    /// <summary>清除并重新扫描之后的结论：已清干净，或还剩几项以及原因。</summary>
    class ResultForm : Form
    {
        public bool OpenQuarantine;

        public ResultForm(string name, DeleteResult r, List<string[]> left, int kept)
        {
            Text = "清除结果";
            Font = Theme.Ui;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            HandleCreated += delegate { Theme.DarkTitle(this); };
            bool clean = left.Count == 0;
            int w = Theme.S(680), y = Theme.S(28), x = Theme.S(28);
            Controls.Add(new Label { Text = r.Canceled ? "已中止" : clean ? (kept > 0 ? "所选已清除，保留 " + kept + " 项" : "已清干净") : "还剩 " + left.Count + " 项", Font = Theme.Big, ForeColor = clean && !r.Canceled ? Theme.Accent : Theme.Warn, AutoSize = true, Location = new Point(x, y) });
            y += Theme.S(56);
            string sub = name + "：清除了 " + r.Done + " 项" + (r.Quarantined > 0 ? "，" + Util.FormatSize(r.Quarantined) + " 移入隔离区" : "") + "，已重新扫描确认。" +
                         (kept > 0 ? "保留的是你没有勾选的项目。" : "");
            if (r.Canceled) sub = name + "：清除了 " + r.Done + " 项后中止，其余没有改动。";
            Controls.Add(new Label { Text = sub, ForeColor = Theme.Sub, AutoSize = false, AutoEllipsis = true, Bounds = new Rectangle(x, y, w - 2 * x, Theme.S(24)) });
            y += Theme.S(36);
            if (!clean)
            {
                var lv = new DarkList { Bounds = new Rectangle(x, y, w - 2 * x, Theme.S(230)), FillColumn = 0 };
                lv.Columns.Add("还剩下的", Theme.S(320));
                lv.Columns.Add("原因", Theme.S(270));
                foreach (var l in left) lv.Items.Add(new ListViewItem(l));
                Controls.Add(lv);
                Shown += delegate { lv.Fit(); };
                y += Theme.S(246);
            }
            var ok = new Btn("完成", null, 1);
            var q = new Btn("打开隔离区", null, 0);
            ok.Location = new Point(w - x - ok.Width, y + Theme.S(8));
            q.Location = new Point(ok.Left - q.Width - Theme.S(8), ok.Top);
            ok.Click += delegate { Close(); };
            q.Click += delegate { OpenQuarantine = true; Close(); };
            q.Visible = r.Done > 0;
            Controls.Add(ok);
            Controls.Add(q);
            ClientSize = new Size(w, y + Theme.S(60));
        }
    }
}
