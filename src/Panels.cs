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

        public static Color[] LevelColors { get { return new[] { Theme.Warn, Theme.Accent2, Theme.Sub, Theme.Accent }; } }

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

            if (app == null && multi == null) { TextRenderer.DrawText(g, L.T("点一个软件，看它是做什么的、能不能删。"), Theme.Ui, Rectangle.Round(card), Theme.Sub, fl | TextFormatFlags.HorizontalCenter); return; }
            if (multi != null)
            {
                long sum = multi.Where(m => m.Size > 0).Sum(m => m.Size);
                int core = multi.Count(m => m.Importance == 0);
                TextRenderer.DrawText(g, L.F("已选中 {0} 个程序{1}", multi.Count, (sum > 0 ? L.F("，合计约 {0}", Util.FormatSize(sum)) : "")), Theme.UiBold,
                    new Rectangle(x0, y, w, S(22)), Theme.Text, fl);
                if (core > 0) TextRenderer.DrawText(g, L.F("其中 {0} 个不建议删：驱动、运行库、安全软件或游戏平台。", core), Theme.Ui, new Rectangle(x0, y + S(30), w, S(22)), Theme.Warn, fl);
                TextRenderer.DrawText(g, string.Join(L.T("、"), multi.Take(12).Select(m => m.Name)) + (multi.Count > 12 ? " …" : ""), Theme.Small,
                    new Rectangle(x0, y + S(core > 0 ? 58 : 30), w, S(20)), Theme.Sub, fl);
                return;
            }

            var a = app;
            // 标题行：名称 + 重要级别标签
            {
                Font tf = Theme.Head;
                string lvl = a.ImportanceText;
                int pw = TextRenderer.MeasureText(lvl, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + S(18);
                int nw = Math.Min(w - pw - S(12), TextRenderer.MeasureText(a.Name, tf, Size.Empty, TextFormatFlags.NoPadding).Width + S(4));
                TextRenderer.DrawText(g, a.Name, tf, new Rectangle(x0, y - S(2), nw, S(24)), Theme.Text, fl);
                Color c = a.Suspect != null ? Theme.Danger : LevelColors[Math.Max(0, Math.Min(3, a.Importance))];
                RectangleF pr = new RectangleF(x0 + nw + S(10), y, pw, S(20));
                Theme.FillRound(g, Color.FromArgb(40, c), pr, S(10));
                TextRenderer.DrawText(g, lvl, Theme.Small, Rectangle.Round(pr), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, a.Suspect ?? a.ImportanceWhy, Theme.Small, new Rectangle((int)pr.Right + S(10), y, x0 + w - (int)pr.Right - S(10), S(20)), c, fl);
            }
            y += S(30);
            int cw = w / 3;
            Field(g, x0, y, cw - S(10), L.T("公司"), a.Publisher.Length > 0 ? a.Publisher : L.T("未知"));
            Field(g, x0 + cw, y, cw - S(10), L.T("版本"), a.Version.Length > 0 ? a.Version : L.T("未知"));
            Field(g, x0 + 2 * cw, y, cw, L.T("安装于"), a.InstallDate.Length > 0 ? a.InstallDate : L.T("未知"));
            y += S(25);
            Field(g, x0, y, w, L.T("用途"), a.Function.Length > 0 ? a.Function : L.T("未知"));
            y += S(25);
            Field(g, x0, y, w, L.T("位置"), a.InstallLocation != null ? a.InstallLocation + (a.LocationGuessed ? L.T("（推断的）") : "") : a.KeptDir != null ? L.F("{0}（游戏库，不会整个删除）", a.KeptDir) : L.T("未知"));
        }

        static void Field(Graphics g, int x, int y, int w, string label, string value)
        {
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            int lw = S(52);
            TextRenderer.DrawText(g, label, Theme.Small, new Rectangle(x, y, lw, S(22)), Theme.Sub, fl);
            TextRenderer.DrawText(g, value, Theme.Ui, new Rectangle(x + lw, y, Math.Max(10, w - lw), S(22)), Theme.Text, fl);
        }
    }

    // =====================================================================
    //  恢复区页
    // =====================================================================
    partial class MainForm
    {
        readonly Panel pageQuar = new Panel();
        PageHead quarHead;
        Btn quarRestore, quarOne, quarErase, quarAll;
        bool quarNewest;     // 刚从别的页面过来找回：选中最新的一批
        readonly DarkList quarList = new DarkList(), quarItems = new DarkList();
        List<QBatch> batches = new List<QBatch>();

        void BuildQuar()
        {
            quarHead = new PageHead(L.T("恢复区"), "");
            quarRestore = Action(L.T("恢复这一批"), null, 1, delegate { RestoreBatch(); }, L.T("把文件、注册信息和系统改动都放回原处"));
            quarOne = Action(L.T("只恢复选中的文件"), null, 0, delegate { RestoreFiles(); }, null);
            quarErase = Action(L.T("永久抹除"), null, 0, delegate { EraseBatches(CurBatches()); }, L.T("立即删除选中的批次，释放空间"));
            quarAll = Action(L.T("全部清空"), null, 0, delegate { EraseBatches(batches); }, L.T("删除恢复区里的全部内容，释放空间"));
            quarHead.Buttons(quarRestore, quarOne, quarErase, quarAll);
            quarList.MultiSelect = true;

            quarList.Dock = DockStyle.Left;
            quarList.Width = S(340);
            quarList.RowHeight(S(46));
            quarList.Columns.Add(L.T("移入的内容"), S(240));
            quarList.Columns.Add(L.T("大小"), S(90), HorizontalAlignment.Right);
            quarList.FillColumn = 0;
            quarList.EmptyText = L.T("恢复区是空的");
            quarList.SubGetter = li => { var b = (QBatch)li.Tag; return L.F("{0}  ·  还剩 {1} 天", b.Created.ToString(L.T("M 月 d 日 HH:mm")), Math.Max(0, Quarantine.RetainDays - b.AgeDays)); };
            quarList.SelectedIndexChanged += delegate { FillQuarItems(); };

            quarItems.Dock = DockStyle.Fill;
            quarItems.MultiSelect = true;
            quarItems.RowHeight(S(46));
            quarItems.Columns.Add(L.T("原来的位置"), S(400));
            quarItems.Columns.Add(L.T("大小"), S(90), HorizontalAlignment.Right);
            quarItems.FillColumn = 0;
            quarItems.EmptyText = "";
            quarItems.SubGetter = li => { var e = li.Tag as string[]; return e == null ? L.T("随整批恢复") : FolderOf(e[2]); };
            quarItems.SelectedIndexChanged += delegate { quarHead.Toggle(quarOne, PickedEntries().Count > 0); };

            var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(S(20), 0, 0, 0) };
            right.Controls.Add(quarItems);
            var wrap = Wrap();
            wrap.Controls.Add(right);
            wrap.Controls.Add(quarList);
            pageQuar.Controls.Add(wrap);
            pageQuar.Controls.Add(quarHead);
        }

        QBatch CurBatch() { return quarList.SelectedItems.Count == 0 ? null : (QBatch)quarList.SelectedItems[0].Tag; }

        List<QBatch> CurBatches() { return quarList.SelectedItems.Cast<ListViewItem>().Select(i => (QBatch)i.Tag).ToList(); }

        List<string[]> PickedEntries()
        {
            var l = new List<string[]>();
            foreach (ListViewItem li in quarItems.SelectedItems) { var e = li.Tag as string[]; if (e != null) l.Add(e); }
            return l;
        }

        async void LoadQuar()
        {
            var cur = CurBatch();
            string keep = cur == null || quarNewest ? null : cur.Name;
            quarNewest = false;
            quarList.EmptyText = L.T("正在读取…");
            quarList.Invalidate();
            batches = await Task.Run(() => Quarantine.List());
            quarList.EmptyText = L.T("恢复区是空的");
            quarList.BeginUpdate();
            quarList.Items.Clear();
            foreach (var b in batches) quarList.Items.Add(new ListViewItem(new[] { b.Label, Util.FormatSize(b.Size) }) { Tag = b, Selected = b.Name == keep });
            if (quarList.Items.Count > 0 && quarList.SelectedItems.Count == 0) quarList.Items[0].Selected = true;
            quarList.EndUpdate();
            quarList.Fit();
            FillQuarItems();
            if (batches.Count == 0) quarHead.Set(L.T("恢复区是空的"), "", L.F("清除的内容会先放在这里，{0} 天内可以恢复。", Quarantine.RetainDays));
            else quarHead.Set(L.T("恢复区占用"), OverviewView.Short(batches.Sum(b => b.Size)), L.F("满 {0} 天自动删除并释放空间；在此之前可以恢复。", Quarantine.RetainDays));
        }

        void FillQuarItems()
        {
            var b = CurBatch();
            quarItems.BeginUpdate();
            quarItems.Items.Clear();
            if (b != null)
            {
                foreach (var e in b.Entries.Take(2000))
                {
                    string size = "";
                    try { var fi = new FileInfo(Path.Combine(e[0], e[1])); if (fi.Exists) size = Util.FormatSize(fi.Length); } catch { }
                    quarItems.Items.Add(new ListViewItem(new[] { NameOf(e[2]), size }) { Tag = e });
                }
                int reg = b.Actions.Count + (b.RegBackup != null ? 1 : 0);
                if (reg > 0) quarItems.Items.Add(new ListViewItem(L.F("注册信息和系统改动的备份，{0} 份", reg)));
            }
            quarItems.EndUpdate();
            quarItems.Fit();
            quarHead.Toggle(quarRestore, b != null);
            int many = quarList.SelectedItems.Count;
            quarErase.Say(many > 1 ? L.F("抹除选中的 {0} 批", many) : L.T("抹除这一批"));
            quarHead.Toggle(quarErase, b != null);
            quarHead.Toggle(quarAll, batches.Count > 1);
            quarHead.Toggle(quarOne, false);
        }

        async void RestoreBatch()
        {
            var b = CurBatch();
            if (CurBatches().Count > 1) { Dlg.Info(this, L.T("一次恢复一批"), L.T("选中了好几批。请只选一批，再点「恢复这一批」。")); return; }
            if (b == null || !Dlg.Ask(this, L.F("恢复「{0}」？", b.Label), L.F("{0} 项会放回原处；原位置已有同名内容的不覆盖。{1}", (b.Entries.Count + b.Actions.Count), (b.Actions.Any(x => x[1] == "reg") ? L.T("\n其中的开机启动、服务和系统改动会重新生效。\n软件自带的卸载程序删掉的文件不在恢复区，还要用的话请重新安装。") : "")), L.T("恢复"), false)) return;
            await DoRestore(b, null);
        }

        async void RestoreFiles()
        {
            var b = CurBatch();
            var e = PickedEntries();
            if (b != null && e.Count > 0) await DoRestore(b, e);
        }

        async Task DoRestore(QBatch b, List<string[]> only)
        {
            Change(L.T("正在恢复…"));
            bool svc = b.Actions.Any(a => { try { return a[1] == "reg" && File.ReadAllText(a[4]).IndexOf("\\Services\\", StringComparison.OrdinalIgnoreCase) >= 0; } catch { return false; } });
            if (only == null && result != null && result.Batches.Contains(b.Name)) result = null;
            var failed = await Task.Run(() => { try { return Quarantine.Restore(b, only == null, only); } catch (Exception ex) { return new List<string> { ex.Message }; } });
            SetBusy(false, failed.Count == 0 ? (only == null ? L.F("已恢复「{0}」{1}", b.Label, (svc ? L.T("，其中的系统服务重启后生效") : "")) : L.F("已恢复 {0} 个文件", only.Count)) : "");
            if (failed.Count > 0) Dlg.Info(this, L.F("有 {0} 项没有恢复", failed.Count), string.Join("\n", failed.Take(15)));
            // 首页上做完的步骤跟着退回
            if (only == null || only.Count == b.Entries.Count)
            {
                if (b.Label == L.T("重复文件")) { StepBack("dup", b.Entries.Count); dups = null; }
                else if (b.Label == L.T("清理的垃圾")) StepBack("look", b.Size);
                else if (b.Actions.Count > 0) StepBack("apps", Math.Max(1, b.Label.Split(new[] { L.T("、") }, StringSplitOptions.None).Length));
            }
            Sys.ForgetAuto();
            appsStale = scanStale = true;     // 别的页面打开时重新读取
            LoadQuar();
        }

        async void EraseBatches(List<QBatch> l)
        {
            l = l.ToList();
            if (l.Count == 0) return;
            string what = string.Join("\n", l.Take(8).Select(b => L.F("· {0}　{1} 项，{2}", b.Label, b.Entries.Count + b.Actions.Count, Util.FormatSize(b.Size))).ToArray()) + (l.Count > 8 ? "\n…" : "");
            if (!Dlg.Ask(this, l.Count == 1 ? L.F("永久抹除「{0}」？", l[0].Label) : L.F("永久抹除 {0} 批？", l.Count), L.F("{0}\n\n整批的文件和注册信息备份会一起删除，之后不能恢复。共 {1}。", what, Util.FormatSize(l.Sum(b => b.Size))), L.T("永久抹除"), true)) return;
            Change(L.T("正在删除…"));
            long freed = await Task.Run(() => l.Sum(b => Quarantine.Erase(b)));
            SetBusy(false, L.F("已释放 {0}", Util.FormatSize(freed)));
            LoadQuar();
            quarBytes = Math.Max(0, quarBytes - l.Sum(b => b.Size));
            LoadQuarSys();
            UpdateHome();
        }
    }
}
