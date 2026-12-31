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
    /// <summary>清理页。左边按安全程度分三档，右边是具体文件。只有“放心清理”默认勾选。</summary>
    partial class MainForm
    {
        readonly Panel pageJunk = new Panel();
        PageHead junkHead;
        Btn junkClean, junkScan, junkNext;
        static readonly string[] LevelTips = { L.T("删了不影响使用"), L.T("可能还用得到"), L.T("你自己的文件和备份") };
        readonly ListBox catList = new ListBox();
        readonly DarkList fileList = new DarkList();
        readonly Label catHint = new Label();
        SearchBox junkSearch;
        List<JunkCategory> junk = new List<JunkCategory>();     // 所选磁盘上的内容；勾选状态与 scan.Junk 共用
        List<JunkItem> junkView = new List<JunkItem>();
        JunkCategory curCat;
        JunkResult cleaned;
        int junkSort = 2;
        bool junkAsc;

        static Color[] LevelColors { get { return new[] { Theme.Accent, Theme.Warn, Theme.Sub }; } }

        void BuildJunk()
        {
            junkHead = new PageHead(L.T("清理垃圾"), "");
            junkClean = Action(L.T("清理"), null, 1, delegate { CleanJunk(); }, null);
            junkScan = new Btn(L.T("重新检查"), null, 0);
            junkScan.Click += delegate { ToggleScan(); };
            var more = More(
                L.T("只选放心清理的"), (Action)delegate { CheckLevel(0); },
                L.T("全不选"), (Action)delegate { CheckLevel(-1); },
                L.T("打开恢复区"), (Action)delegate { Go(PQuar); });
            junkNext = new Btn(L.T("回首页看下一步"), null, 1);
            junkNext.Click += delegate { if (cleaned == null && KeepKey() != null) { StepDone(KeepKey(), -1); UpdateHome(); } Go(PHome); };
            junkHead.Buttons(junkClean, junkNext, more, junkScan);

            var bar = new Panel { Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Bg };
            int x = S(28);
            DriveChipsInto(bar, ref x, S(2));

            catList.DrawMode = DrawMode.OwnerDrawVariable;
            catList.BorderStyle = BorderStyle.None;
            catList.BackColor = Theme.Bg;
            catList.IntegralHeight = false;
            catList.Dock = DockStyle.Left;
            catList.Width = S(300);
            catList.MeasureItem += delegate(object o, MeasureItemEventArgs e) { e.ItemHeight = e.Index >= 0 && catList.Items[e.Index] is string ? S(38) : S(42); };
            catList.DrawItem += DrawCat;
            catList.HandleCreated += delegate { Theme.DarkScroll(catList); };
            int lastIdx = -1;
            catList.SelectedIndexChanged += delegate
            {
                // 分组标题不能选中：跳到移动方向上的下一项
                int i = catList.SelectedIndex;
                if (i >= 0 && catList.Items[i] is string) { catList.SelectedIndex = i < lastIdx && i > 0 ? i - 1 : Math.Min(i + 1, catList.Items.Count - 1); return; }
                lastIdx = i;
                ShowCategory(catList.SelectedItem as JunkCategory);
            };
            catList.MouseDown += delegate(object o, MouseEventArgs e)
            {
                int i = catList.IndexFromPoint(e.Location);
                if (i >= 0 && e.X <= S(40)) ToggleCat(catList.Items[i] as JunkCategory);
            };
            catList.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Space) { ToggleCat(catList.SelectedItem as JunkCategory); e.Handled = e.SuppressKeyPress = true; } };

            fileList.Dock = DockStyle.Fill;
            fileList.VirtualMode = true;
            fileList.MultiSelect = true;
            fileList.RowHeight(S(48));
            fileList.Columns.Add(L.T("文件"), S(400));
            fileList.Columns.Add(L.T("多久没用"), S(96), HorizontalAlignment.Right);
            fileList.Columns.Add(L.T("大小"), S(96), HorizontalAlignment.Right);
            fileList.FillColumn = 0;
            fileList.SortColumn = 2;
            fileList.SortAsc = false;
            fileList.RetrieveVirtualItem += delegate(object o, RetrieveVirtualItemEventArgs e)
            {
                JunkItem it = e.ItemIndex < junkView.Count ? junkView[e.ItemIndex] : new JunkItem { FsPath = "" };
                int d = it.IdleDays;
                e.Item = new ListViewItem(new[] { it.RecycleDrive != null ? it.FsPath : NameOf(it.FsPath), d < 0 ? "" : d == 0 ? L.T("今天用过") : JunkItem.Ago(d), Util.FormatSize(it.Size) });
                e.Item.Tag = it;
            };
            fileList.SubGetter = li => { var it = (JunkItem)li.Tag; return it.RecycleDrive != null ? it.Why : FolderOf(it.FsPath) + (curCat != null && it.Why.Length > 0 && it.Why != curCat.Hint ? "  ·  " + it.Why : ""); };
            fileList.CheckGetter = li => ((JunkItem)li.Tag).Checked;
            fileList.CheckToggle = li => { if (isBusy) return; var it = (JunkItem)li.Tag; it.Checked = !it.Checked; JunkChanged(); };
            fileList.DoubleClick += delegate { RevealJunk(); };
            fileList.ColumnClick += delegate(object o, ColumnClickEventArgs e)
            {
                if (junkSort == e.Column) junkAsc = !junkAsc; else { junkSort = e.Column; junkAsc = e.Column == 0; }
                fileList.SortColumn = junkSort;
                fileList.SortAsc = junkAsc;
                FillJunkFiles();
            };
            fileList.ContextMenuStrip = PopMenu(() => !isBusy && fileList.SelectedIndices.Count > 0,
                L.T("勾选"), (Action)delegate { CheckSelected(true); },
                L.T("取消勾选"), (Action)delegate { CheckSelected(false); },
                L.T("打开所在位置"), (Action)RevealJunk);

            junkSearch = new SearchBox(L.T("搜索文件名"));
            junkSearch.Width = S(210);
            junkSearch.List = fileList;
            junkSearch.Box.TextChanged += delegate { FillJunkFiles(); };
            var top = new Panel { Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Bg, Width = S(500) };
            top.Padding = new Padding(S(8), 0, 0, S(10));
            junkSearch.Dock = DockStyle.Right;
            catHint.AutoSize = false;
            catHint.Dock = DockStyle.Fill;
            catHint.TextAlign = ContentAlignment.MiddleLeft;
            catHint.AutoEllipsis = true;
            catHint.ForeColor = Theme.Sub;
            top.Controls.Add(catHint);
            top.Controls.Add(junkSearch);

            var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(S(16), 0, 0, 0) };
            right.Controls.Add(fileList);
            right.Controls.Add(top);
            var wrap = Wrap();
            wrap.Controls.Add(right);
            wrap.Controls.Add(catList);
            pageJunk.Controls.Add(wrap);
            pageJunk.Controls.Add(bar);
            pageJunk.Controls.Add(junkHead);
        }

        static string NameOf(string p) { string n = Path.GetFileName(p); return n.Length > 0 ? n : p; }
        static string FolderOf(string p) { return Path.GetDirectoryName(p) ?? p; }

        JunkItem FirstJunkSel()
        {
            int i = fileList.SelectedIndices.Count == 0 ? -1 : fileList.SelectedIndices[0];
            return i >= 0 && i < junkView.Count ? junkView[i] : null;
        }

        void RevealJunk()
        {
            var it = FirstJunkSel();
            if (it == null) return;
            if (it.RecycleDrive != null) Open("shell:RecycleBinFolder"); else Reveal(it.FsPath);
        }

        void CheckSelected(bool v)
        {
            foreach (int i in fileList.SelectedIndices) if (i < junkView.Count) junkView[i].Checked = v;
            JunkChanged();
        }

        void ToggleCat(JunkCategory c)
        {
            if (c == null || isBusy) return;
            bool all = c.Items.All(i => i.Checked);
            foreach (var it in c.Items) it.Checked = !all;
            JunkChanged();
        }

        void CheckLevel(int max)
        {
            foreach (var c in junk) foreach (var it in c.Items) it.Checked = c.Level <= max;
            JunkChanged();
        }

        void JunkChanged()
        {
            cleaned = null;
            catList.Invalidate();
            fileList.Invalidate();
            UpdateJunkHead();
        }

        void DrawCat(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, r);
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            var head = catList.Items[e.Index] as string;
            if (head != null)
            {
                int lv = Array.IndexOf(JunkItem.LevelNames, head);
                int hw = TextRenderer.MeasureText(g, head, Theme.UiBold, Size.Empty, fl & ~TextFormatFlags.EndEllipsis).Width + S(8);
                TextRenderer.DrawText(g, head, Theme.UiBold, new Rectangle(r.X + S(8), r.Y + S(8), hw, r.Height - S(8)), LevelColors[lv], fl);
                TextRenderer.DrawText(g, LevelTips[lv], Theme.Small, new Rectangle(r.X + S(8) + hw, r.Y + S(9), r.Width - hw - S(92), r.Height - S(8)), Theme.Sub, fl);
                TextRenderer.DrawText(g, OverviewView.Short(junk.Where(c => c.Level == lv).Sum(c => c.Total)), Theme.Small, new Rectangle(r.Right - S(88), r.Y + S(8), S(76), r.Height - S(8)), Theme.Sub, fl | TextFormatFlags.Right);
                return;
            }
            var cat = (JunkCategory)catList.Items[e.Index];
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            var card = new RectangleF(r.X, r.Y + 1, r.Width - S(4), r.Height - 3);
            if (sel) Theme.FillRound(g, Theme.PanelHi, card, S(8));
            if (sel && catList.Focused && KeyNavFilter.On) Theme.DrawRound(g, Theme.Accent2, card, S(8));
            int n = cat.Items.Count(i => i.Checked), cs = S(17);
            Theme.DrawCheck(g, new Rectangle(r.X + S(10), r.Y + (r.Height - cs) / 2, cs, cs), n == 0 ? 0 : n == cat.Items.Count ? 1 : 2);
            int sw = S(76);
            TextRenderer.DrawText(g, cat.Name, sel ? Theme.UiBold : Theme.Ui, new Rectangle(r.X + S(40), r.Y, r.Width - S(56) - sw, r.Height - 2), Theme.Text, fl);
            TextRenderer.DrawText(g, OverviewView.Short(cat.Total), Theme.Ui, new Rectangle(r.Right - S(12) - sw, r.Y, sw, r.Height - 2), n > 0 ? Theme.Text : Theme.Sub, fl | TextFormatFlags.Right);
        }

        void ShowCategory(JunkCategory c)
        {
            curCat = c;
            catHint.Text = c == null ? "" : (c.Level == 0 || c.NoQuarantine ? L.T("永久删除。") : L.F("{0} 天内可恢复。", Quarantine.RetainDays)) + c.Hint + (c.Hint.Length > 0 ? (L.En ? "." : L.T("。")) : "");
            FillJunkFiles();
            UpdateJunkHead();
        }

        void FillJunkFiles()
        {
            string q = junkSearch.Box.Text.Trim();
            IEnumerable<JunkItem> v = curCat == null ? new List<JunkItem>() : curCat.Items;
            if (q.Length > 0) v = v.Where(i => i.FsPath.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
            v = junkSort == 0 ? v.OrderBy(i => NameOf(i.FsPath), StringComparer.CurrentCultureIgnoreCase) : junkSort == 1 ? v.OrderBy(i => i.IdleDays) : v.OrderBy(i => i.Size);
            junkView = v.ToList();
            if (!junkAsc) junkView.Reverse();
            fileList.EmptyText = q.Length > 0 && curCat != null ? L.T("没有匹配的文件") : scanning || scan == null ? "" : junk.Count == 0 ? L.T("没有需要清理的内容") : "";
            fileList.SetCount(junkView.Count);
            fileList.Fit();
        }

        void RebuildJunk()
        {
            string keep = curCat == null ? null : curCat.Name;
            junk = scan == null ? new List<JunkCategory>() : scan.Junk.Select(c => c.On(driveOn)).Where(c => c.Items.Count > 0).OrderBy(c => c.Level).ThenByDescending(c => c.Total).ToList();
            catList.BeginUpdate();
            catList.Items.Clear();
            int lv = -1;
            foreach (var c in junk)
            {
                if (c.Level != lv) { lv = c.Level; catList.Items.Add(JunkItem.LevelNames[lv]); }
                catList.Items.Add(c);
            }
            catList.EndUpdate();
            var pick = junk.FirstOrDefault(c => c.Name == keep) ?? junk.FirstOrDefault();
            if (pick != null) catList.SelectedItem = pick;
            ShowCategory(pick);
            UpdateJunkHead();
        }

        /// <summary>首页说的是全部磁盘，从那里过来时取消磁盘筛选，数字才对得上。</summary>
        void AllDrives()
        {
            if (scan == null || driveChips.All(c => c.Checked)) return;
            foreach (Chip k in driveChips) { k.Checked = true; driveOn.Add((string)k.Tag); }
            ScanChanged();
        }

        /// <summary>从别的页面过来，直接看某一类。</summary>
        void OpenJunk(string name)
        {
            cleaned = null;     // 从首页进来看下一档：不再显示上一步的结论
            AllDrives();
            Go(PJunk);
            UpdateJunkHead();
            var c = junk.FirstOrDefault(x => x.Name == name);
            if (c == null && scan != null)
            {
                foreach (Chip k in driveChips) { k.Checked = true; driveOn.Add((string)k.Tag); }
                ScanChanged();
                c = junk.FirstOrDefault(x => x.Name == name);
            }
            if (c != null) { catList.SelectedItem = c; catList.Focus(); }
        }

        /// <summary>正在看“先看一眼”或“由你判断”的分类时，对应首页的哪一步。</summary>
        string KeepKey() { return curCat == null || curCat.Level == 0 ? null : curCat.Level == 1 ? "look" : "mine"; }

        void UpdateJunkHead()
        {
            var on = junk.SelectMany(c => c.Items).Where(i => i.Checked).ToList();
            long size = on.Sum(i => i.Size);
            junkHead.Toggle(junkClean, !scanning && on.Count > 0);
            junkNext.Say(cleaned != null ? L.T("回首页看下一步") : L.T("都留着，看下一步"));
            junkHead.Toggle(junkNext, !scanning && scan != null && on.Count == 0 && (cleaned != null || KeepKey() != null));
            if (scanning) { junkHead.Set(L.T("正在检查磁盘"), scanPct > 0 ? scanPct + "%" : "", Checking); return; }
            if (scan == null) { junkHead.Set(L.T("还没有检查磁盘"), "", scanNote.Length > 0 ? scanNote : L.T("点「检查」找出可以清理的文件。")); return; }
            if (cleaned != null)
            {
                string t = cleaned.Quarantined > 0 ? L.F("另有 {0} 移到恢复区，{1} 天后自动释放。", OverviewView.Short(cleaned.Quarantined), Quarantine.RetainDays) : "";
                if (cleaned.Failed.Count > 0) t += L.F("{0} 个文件正在使用，已跳过。", cleaned.Failed.Count);
                junkHead.Set(cleaned.Freed == 0 && cleaned.Quarantined > 0 ? L.T("已移到恢复区") : L.T("已清理"), OverviewView.Short(cleaned.Freed == 0 && cleaned.Quarantined > 0 ? cleaned.Quarantined : cleaned.Freed),
                    cleaned.Freed == 0 && cleaned.Quarantined > 0 ? L.F("{0} 天内可以恢复，之后自动释放空间。", Quarantine.RetainDays) : t);
                return;
            }
            if (on.Count == 0) { junkHead.Set(junk.Count == 0 ? L.T("没有要清的垃圾") : L.T("还没有选择"), "", junk.Count == 0 ? L.T("没有需要清理的内容。") : L.T("勾选左边的分类，或右边的单个文件。")); return; }
            long back = on.Where(Recoverable).Sum(i => i.Size);
            junkHead.Set(L.T("已选"), OverviewView.Short(size), back == 0 ? L.T("都会永久删除。") : back == size ? L.F("先移到恢复区，{0} 天内可恢复。", Quarantine.RetainDays)
                : L.F("{0} 永久删除，{1} 先移到恢复区、{2} 天内可恢复。", OverviewView.Short(size - back), OverviewView.Short(back), Quarantine.RetainDays));
            junkClean.Say(L.F("清理 {0}", OverviewView.Short(size)));
        }

        static bool Recoverable(JunkItem i) { return i.Risk >= 2 && !i.NoQuarantine; }

        /// <summary>概况页的主按钮：只清理“放心清理”这一档，不改动用户在清理页的其他勾选。</summary>
        void CleanSafe()
        {
            if (scan == null) return;
            var safe = scan.Junk.Where(c => c.Level == 0 && c.Items.Count > 0).ToList();
            int k = Dlg.ChooseCareful(this, L.F("清理 {0}？", OverviewView.Short(safe.Sum(c => c.Total))), CleanText(safe, i => true), false, 1, L.T("看看有哪些"), L.T("取消"), L.T("清理"));
            if (k == 0) { AllDrives(); Go(PJunk); return; }
            if (k != 2) return;
            Go(PJunk);
            var off = scan.Junk.SelectMany(c => c.Items).Where(i => i.Checked).ToList();
            foreach (var i in off) i.Checked = false;
            foreach (var i in safe.SelectMany(c => c.Items)) i.Checked = true;
            RunClean(safe, off);
        }

        static string CleanText(List<JunkCategory> list, Func<JunkItem, bool> on)
        {
            var gone = new List<string>();
            var back = new List<string>();
            foreach (var c in list)
            {
                var it = c.Items.Where(on).ToList();
                if (it.Count == 0) continue;
                (Recoverable(it[0]) ? back : gone).Add(L.F("· {0}　{1}{2}", c.Name, L.F(L.T("{0} 项，{1}"), it.Count, OverviewView.Short(it.Sum(i => i.Size))), (c.Level == 2 && it.Count <= 8 ? (L.En ? ": " : L.T("：")) + string.Join(L.Comma, it.Take(4).Select(i => NameOf(i.FsPath)).ToArray()) + (it.Count > 4 ? L.T(" 等") : "") : "")));
            }
            return (gone.Count > 0 ? L.F("永久删除，不能恢复：\n{0}", string.Join("\n", gone)) : "") + (gone.Count > 0 && back.Count > 0 ? "\n\n" : "") +
                   (back.Count > 0 ? L.F("先移到恢复区，{0} 天内可恢复：\n", Quarantine.RetainDays) + string.Join("\n", back) : "");
        }

        void CleanJunk()
        {
            var on = junk.SelectMany(c => c.Items).Where(i => i.Checked).ToList();
            if (on.Count == 0) return;
            int unsure = on.Count(i => i.Level == 2);
            var vd = on.Where(i => JunkScanner.VDisk.Contains(Path.GetExtension(i.FsPath))).ToList();
            bool careful = vd.Count > 0 || on.Any(i => i.Level > 0 && !Recoverable(i));     // 红色只用于不能恢复、又需要先看一眼的内容
            string text = CleanText(junk, i => i.Checked) + (unsure > 0 ? L.F("\n\n其中 {0} 项无法判断是否重要，请确认你不再需要它们。", unsure) : "") + (vd.Count > 0 ? L.F("\n\n「{0}」是虚拟机磁盘，删除会丢失里面的全部内容。", NameOf(vd[0].FsPath)) : "");
            if (Dlg.ChooseCareful(this, L.F("清理 {0}？", OverviewView.Short(on.Sum(i => i.Size))), text, careful, on.All(Recoverable) && !careful ? 1 : 0, L.T("取消"), L.T("清理")) == 1) RunClean(junk, null);
        }

        async void RunClean(List<JunkCategory> list, List<JunkItem> restoreChecks)
        {
            Change(L.T("正在清理…"));
            CancellationToken tk = cts.Token;
            // 清理会改写分类里的列表，所以交给它一份副本，回来后按“已经不在原处”的路径更新
            var copy = list.Select(c => c.On(null)).ToList();
            var size = copy.SelectMany(c => c.Items).Where(i => i.Checked).GroupBy(i => i.FsPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Size, StringComparer.OrdinalIgnoreCase);
            var step = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);     // 清理前先记下每个文件属于首页的哪一步
            foreach (var c in copy) foreach (var i in c.Items) if (i.Checked) step[i.FsPath] = c.Level == 0 ? "junk" : c.Level == 1 ? "look" : "mine";
            JunkResult r = null;
            string err = null;
            try { r = await Task.Run(() => JunkScanner.Clean(copy, Report, tk)); }
            catch (Exception ex) { err = ex.Message; }
            if (restoreChecks != null) foreach (var i in restoreChecks) i.Checked = true;
            SetBusy(false, "");
            if (r == null) { Dlg.Info(this, L.T("清理没有完成"), err); RunScan(); return; }
            // 首页的步骤按实际清掉的内容记，不按清单里有哪些分类记
            foreach (var g in r.Gone.Where(step.ContainsKey).GroupBy(p => step[p])) StepDone(g.Key, g.Sum(p => size[p]));
            Forget(r.Gone.Where(size.ContainsKey).Select(p => new KeyValuePair<string, long>(p, size[p])).ToList());
            cleaned = r;
            quarBytes += r.Quarantined;
            LoadQuarSys();
            ScanChanged();
            if (pageJunk.Visible) junkNext.Focus();
        }

        /// <summary>有文件被清理或移走：从扫描结果里扣掉，三页的数字立即更新，不必重新检查。</summary>
        void Forget(List<KeyValuePair<string, long>> gone)
        {
            if (scan == null || gone.Count == 0) return;
            var set = new HashSet<string>(gone.Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var c in scan.Junk) c.Items.RemoveAll(i => set.Contains(i.FsPath));
            foreach (var d in scan.Drives) { d.Forget(gone); DiskScan.Sort(d.Tree); }
        }
    }
}
