using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>程序页底部的信息卡：选中程序的功能、开发公司、空间、安装/使用时间、位置、重要级别。</summary>
    class AppDetail : Flat
    {
        AppEntry app;
        List<AppEntry> multi;

        public static readonly Color[] LevelColors = { Theme.Accent2, Theme.Accent, Theme.Sub, Theme.Warn };

        public void Show(AppEntry a) { app = a; multi = null; Invalidate(); }
        public void ShowMany(List<AppEntry> l) { app = null; multi = l; Invalidate(); }
        public AppEntry Current { get { return app; } }

        static int S(int v) { return Theme.S(v); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF card = new RectangleF(0, S(6), Width - S(2), Height - S(8));
            Theme.FillRound(g, Theme.Panel, card, S(12));
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            int x0 = S(18), y = S(16), w = Width - S(36);

            if (app == null && multi == null)
            {
                TextRenderer.DrawText(g, "在上面的列表里选中一个程序，这里会显示它的主要功能、开发公司、占用空间、安装时间、最近使用时间和重要级别。",
                    Theme.Ui, new Rectangle(x0, S(6), w, Height - S(8)), Theme.Sub, fl);
                return;
            }
            if (multi != null)
            {
                long sum = multi.Where(m => m.Size > 0).Sum(m => m.Size);
                int core = multi.Count(m => m.Importance == 0);
                TextRenderer.DrawText(g, "已选中 " + multi.Count + " 个程序" + (sum > 0 ? "，合计约 " + Util.FormatSize(sum) : ""), Theme.UiBold,
                    new Rectangle(x0, y, w, S(22)), Theme.Text, fl);
                string t = "可以点击「卸载并清理」批量处理（Ctrl / Shift 多选）。";
                if (core > 0) t = "⚠ 其中 " + core + " 个是「核心·勿删」级别（驱动、运行库、安全软件或游戏平台），建议不要卸载。  " + t;
                TextRenderer.DrawText(g, t, Theme.Ui, new Rectangle(x0, y + S(30), w, S(22)), core > 0 ? Theme.Warn : Theme.Sub, fl);
                TextRenderer.DrawText(g, string.Join("、", multi.Take(12).Select(m => m.Name)) + (multi.Count > 12 ? " …" : ""), Theme.Small,
                    new Rectangle(x0, y + S(58), w, S(20)), Theme.Sub, fl);
                return;
            }

            var a = app;
            // 标题行：名称 + 重要级别标签
            using (var tf = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold))
            {
                string lvl = a.ImportanceText;
                int pw = TextRenderer.MeasureText(lvl, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + S(18);
                int nw = Math.Min(w - pw - S(12), TextRenderer.MeasureText(a.Name, tf, Size.Empty, TextFormatFlags.NoPadding).Width + S(4));
                TextRenderer.DrawText(g, a.Name, tf, new Rectangle(x0, y - S(2), nw, S(24)), Theme.Text, fl);
                Color c = LevelColors[Math.Max(0, Math.Min(3, a.Importance))];
                RectangleF pr = new RectangleF(x0 + nw + S(10), y, pw, S(20));
                Theme.FillRound(g, Color.FromArgb(40, c), pr, S(10));
                TextRenderer.DrawText(g, lvl, Theme.Small, Rectangle.Round(pr), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, a.ImportanceWhy, Theme.Small, new Rectangle((int)pr.Right + S(10), y, x0 + w - (int)pr.Right - S(10), S(20)), c, fl);
            }
            y += S(30);
            Field(g, x0, y, w, "主要功能", a.FunctionText.Length > 0 ? a.FunctionText : "—");
            y += S(26);
            int cw = w / 3;
            string used = a.IdleDays < 0 ? "没有记录（未通过开始菜单 / 桌面启动过，或记录被清除）" :
                a.LastUsed.ToString("yyyy-MM-dd") + "（" + a.UsedText + (a.RunCount > 0 ? "，记录到 " + a.RunCount + " 次" : "") + "）";
            Field(g, x0, y, cw - S(10), "开发公司", a.Publisher.Length > 0 ? a.Publisher : "未知");
            Field(g, x0 + cw, y, cw - S(10), "版本", a.Version.Length > 0 ? a.Version : "—");
            Field(g, x0 + 2 * cw, y, cw, "类型", a.KindText + (a.Launcher != null ? " · " + a.Launcher : ""));
            y += S(26);
            Field(g, x0, y, cw - S(10), "占用空间", a.Size >= 0 ? Util.FormatSize(a.Size) : (a.DetailsLoaded ? "未知" : "计算中…"));
            Field(g, x0 + cw, y, cw - S(10), "安装时间", a.InstallDate.Length > 0 ? a.InstallDate : "未知");
            Field(g, x0 + 2 * cw, y, cw, "最近使用", used);
            y += S(26);
            string loc = a.InstallLocation != null ? a.InstallLocation + (a.LocationNote.Length > 0 ? "   （" + a.LocationNote + "）" : "")
                                                   : "未知" + (a.LocationNote.Length > 0 ? "（" + a.LocationNote + "）" : "");
            Field(g, x0, y, w, "安装位置", loc);
            if (a.AdviceText.Length > 0 && a.Importance != 0)
            {
                y += S(26);
                Field(g, x0, y, w, "建议", a.AdviceText + (a.AdviceWhy.Length > 0 ? "：" + a.AdviceWhy : ""));
            }
        }

        static void Field(Graphics g, int x, int y, int w, string label, string value)
        {
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            int lw = S(66);
            TextRenderer.DrawText(g, label, Theme.Small, new Rectangle(x, y, lw, S(22)), Theme.Sub, fl);
            TextRenderer.DrawText(g, value, Theme.Ui, new Rectangle(x + lw, y, Math.Max(10, w - lw), S(22)), Theme.Text, fl);
        }
    }

    /// <summary>隔离区管理：查看、恢复、永久删除。</summary>
    class QuarantineForm : Form
    {
        readonly DarkList lv = new DarkList();
        readonly Label sum = new Label();
        List<QBatch> batches = new List<QBatch>();
        bool busy;

        public QuarantineForm()
        {
            Text = "隔离区";
            Font = Theme.Ui;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Theme.S(980), Theme.S(560));
            MinimumSize = new Size(Theme.S(720), Theme.S(380));
            MinimizeBox = false;
            ShowInTaskbar = false;
            HandleCreated += delegate { Theme.DarkTitle(this); };

            var head = new Panel { Dock = DockStyle.Top, Height = Theme.S(88), BackColor = Theme.Bg };
            head.Controls.Add(new Label { Text = "隔离区", Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold), ForeColor = Theme.Text,
                AutoSize = true, Location = new Point(Theme.S(24), Theme.S(16)) });
            head.Controls.Add(new Label { Text = "卸载残留、需要确认的垃圾文件会先移到这里（同一磁盘内移动，不额外占空间），保留 " + Quarantine.RetainDays +
                " 天后自动永久删除。恢复会放回原位置，并导入当时的注册表备份。", ForeColor = Theme.Sub, AutoSize = true, Location = new Point(Theme.S(26), Theme.S(52)) });

            lv.Dock = DockStyle.Fill;
            lv.MultiSelect = true;
            lv.Columns.Add("内容", Theme.S(360));
            lv.Columns.Add("移入时间", Theme.S(150));
            lv.Columns.Add("项目数", Theme.S(80), HorizontalAlignment.Right);
            lv.Columns.Add("大小", Theme.S(100), HorizontalAlignment.Right);
            lv.Columns.Add("剩余", Theme.S(90), HorizontalAlignment.Right);
            lv.FillColumn = 0;
            lv.EmptyText = "隔离区是空的";
            lv.SelectedIndexChanged += delegate
            {
                if (lv.SelectedItems.Count != 1) return;
                var b = (QBatch)lv.SelectedItems[0].Tag;
                sum.Text = string.Join("；", b.Entries.Take(4).Select(x => x[2]).ToArray()) + (b.Entries.Count > 4 ? " …" : "");
            };
            var wrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(24), 0, Theme.S(16), 0), BackColor = Theme.Bg };
            wrap.Controls.Add(lv);

            var foot = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(64), BackColor = Theme.Bg };
            var bRestore = new Btn("恢复所选", null, 1);
            var bPurge = new Btn("永久抹除所选", null, 2);
            var bOpen = new Btn("打开文件夹", null, 0);
            var bClose = new Btn("关闭", null, 0);
            int y = Theme.S(15);
            bRestore.Location = new Point(Theme.S(24), y);
            bPurge.Location = new Point(bRestore.Right + Theme.S(8), y);
            bOpen.Location = new Point(bPurge.Right + Theme.S(8), y);
            sum.AutoSize = false;
            sum.AutoEllipsis = true;
            sum.ForeColor = Theme.Sub;
            sum.SetBounds(bOpen.Right + Theme.S(16), y + Theme.S(8), foot.Width - bClose.Width - Theme.S(48) - bOpen.Right, Theme.S(22));
            sum.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            bClose.Location = new Point(foot.Width - bClose.Width - Theme.S(24), y);
            bClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            foot.Controls.AddRange(new Control[] { bRestore, bPurge, bOpen, sum, bClose });

            bClose.Click += delegate { Close(); };
            bOpen.Click += delegate
            {
                var s = Sel();
                string d = s.Count > 0 ? s[0].Dirs[0] : Quarantine.AllRoots().FirstOrDefault();
                if (d != null) Process.Start("explorer.exe", "\"" + d + "\"");
            };
            bRestore.Click += async delegate
            {
                var s = Sel();
                if (s.Count == 0 || busy) return;
                if (MessageBox.Show(this, "把选中的 " + s.Count + " 批内容恢复到原来的位置，并导入当时的注册表备份？", "恢复",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                busy = true; sum.Text = "正在恢复…";
                var failed = await Task.Run(() => s.SelectMany(b => Quarantine.Restore(b, true, null)).ToList());
                busy = false;
                bool svc = s.Any(b => b.Actions.Any(a => a[1] == "reg"));
                MessageBox.Show(this, failed.Count == 0 ? "已恢复。" + (svc ? "\r\n如果其中有系统服务，重启后生效。" : "") : "部分未能恢复：\r\n" + string.Join("\r\n", failed.Take(15)), "恢复结果");
                Reload();
            };
            bPurge.Click += async delegate
            {
                var s = Sel();
                if (s.Count == 0 || busy) return;
                long size = s.Sum(b => b.Size);
                if (MessageBox.Show(this, "永久抹除选中的 " + s.Count + " 批内容（" + Util.FormatSize(size) + "）？\r\n\r\n文件和注册表备份会一起删除，之后无法恢复。", "永久抹除",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                busy = true; sum.Text = "正在删除…";
                long freed = await Task.Run(() => s.Sum(b => Quarantine.Erase(b)));
                busy = false;
                sum.Text = "已释放 " + Util.FormatSize(freed);
                Reload();
            };

            Controls.Add(wrap);
            Controls.Add(head);
            Controls.Add(foot);
            Shown += delegate { Reload(); };
        }

        List<QBatch> Sel()
        {
            var l = new List<QBatch>();
            foreach (ListViewItem li in lv.SelectedItems) l.Add((QBatch)li.Tag);
            if (l.Count == 0 && batches.Count > 0) MessageBox.Show(this, "请先选中要处理的批次。", Text);
            return l;
        }

        async void Reload()
        {
            sum.Text = "正在读取…";
            batches = await Task.Run(() => Quarantine.List());
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var b in batches)
            {
                int left = Math.Max(0, Quarantine.RetainDays - b.AgeDays);
                var li = new ListViewItem(new[] { b.Label, b.Created.ToString("yyyy-MM-dd HH:mm"), (b.Entries.Count + b.Actions.Count).ToString(), Util.FormatSize(b.Size), left + " 天" });
                li.Tag = b;
                lv.Items.Add(li);
            }
            lv.EndUpdate();
            lv.Fit();
            sum.Text = "共 " + batches.Count + " 批，" + Util.FormatSize(batches.Sum(b => b.Size));
        }
    }
}
