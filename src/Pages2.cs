using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>开机启动页、默认应用页。</summary>
    partial class MainForm
    {
        readonly Panel pageStart = new Panel(), pageAssoc = new Panel();

        // 开机启动页
        readonly DarkList startList = new DarkList();
        readonly Label startSub = new Label();
        SearchBox startSearch;
        List<StartupItem> startItems = new List<StartupItem>();
        bool startLoading;
        int startGen;

        // 默认应用页
        readonly DarkList typeList = new DarkList(), handList = new DarkList();
        readonly Label assocSub = new Label(), handTitle = new Label();
        List<FileType> types = new List<FileType>();
        List<Handler> hands = new List<Handler>();
        readonly Dictionary<string, Image> exeIcons = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        bool assocLoaded;
        int handGen;

        Image ExeIcon(string exe)
        {
            if (exe == null) return null;
            Image img;
            lock (exeIcons) if (exeIcons.TryGetValue(exe, out img)) return img;
            img = null;
            try { if (File.Exists(exe)) using (var ico = Icon.ExtractAssociatedIcon(exe)) img = ico.ToBitmap(); } catch { }
            lock (exeIcons) exeIcons[exe] = img;
            return img;
        }

        Panel Head(Panel page, string title, Label sub, int height)
        {
            page.Dock = DockStyle.Fill;
            page.BackColor = Theme.Bg;
            var head = new Panel { Dock = DockStyle.Top, Height = S(height), BackColor = Theme.Bg, Width = S(1000) };
            head.Controls.Add(Lbl(title, Theme.Title, Theme.Text, S(24), S(18)));
            sub.ForeColor = Theme.Sub;
            sub.BackColor = Theme.Bg;
            sub.AutoSize = true;
            sub.Location = new Point(S(28), S(58));
            head.Controls.Add(sub);
            return head;
        }

        // =====================================================================
        //  开机启动页
        // =====================================================================

        void BuildStart()
        {
            var head = Head(pageStart, "开机启动", startSub, 132);
            startSub.Text = "开机会自动运行的程序排在最上面。取消勾选 = 禁止它开机启动（随时可以再勾回来）；在下面「其他程序」里打勾 = 加入开机启动。";

            startSearch = new SearchBox("搜索程序名称或功能");
            startSearch.Box.TextChanged += delegate { FillStart(); };
            startSearch.Location = new Point(head.Width - S(20) - startSearch.Width, S(22));
            startSearch.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            head.Controls.Add(startSearch);

            Btn[] row = {
                Action("刷新", "", 0, delegate { LoadStart(); }, "重新读取所有开机启动项"),
                Action("打开位置", "", 0, delegate { var it = SelStart(); if (it != null) Reveal(it.LnkPath ?? it.Exe); }, "在资源管理器中定位这个程序"),
                Action("删除失效项", "", 2, delegate { DeleteMissingStart(); }, "删除要启动的程序已经不存在的启动项（注册表值先备份）"),
                Action("任务管理器", "", 0, delegate { try { Process.Start("taskmgr.exe", "/0 /startup"); } catch { } }, "用 Windows 任务管理器查看启动影响")
            };
            int x = S(28);
            foreach (Btn b in row) { b.Location = new Point(x, S(88)); head.Controls.Add(b); x += b.Width + S(8); }

            startList.Dock = DockStyle.Fill;
            startList.Columns.Add("名称", S(250));
            startList.Columns.Add("状态", S(84));
            startList.Columns.Add("主要功能", S(210));
            startList.Columns.Add("开发公司", S(130));
            startList.Columns.Add("来源", S(140));
            startList.Columns.Add("建议", S(240));
            startList.FillColumn = 0;
            startList.EmptyText = "正在读取开机启动项…";
            startList.HeaderGetter = li => li.Tag as string;
            startList.CheckGetter = li => { var it = li.Tag as StartupItem; return it != null && !it.Candidate && it.Enabled && !it.Missing; };
            startList.CheckToggle = li => { var it = li.Tag as StartupItem; if (it != null) ToggleStart(it); };
            startList.IconGetter = li =>
            {
                var it = li.Tag as StartupItem;
                if (it == null) return null;
                return (it.IconImg as Image) ?? (it.App != null ? it.App.IconImg as Image : null) ?? Theme.LetterIcon(it.Name);
            };
            startList.PillColor = (li, col) =>
            {
                var it = li.Tag as StartupItem;
                if (it == null || col != 1) return Color.Empty;
                if (it.Candidate) return Color.Empty;
                return it.Missing ? Theme.Danger : it.Enabled ? Theme.Accent : Theme.Sub;
            };
            startList.SelectedIndexChanged += delegate
            {
                var it = startList.SelectedItems.Count == 1 ? startList.SelectedItems[0].Tag as StartupItem : null;
                if (it == null || isBusy) return;
                status.Text = it.Name + "   ·   " + (it.Candidate ? "程序：" + it.Exe : it.SourceText + "   ·   命令：" + it.Command);
            };
            startList.DoubleClick += delegate { var it = SelStart(); if (it != null) ToggleStart(it); };

            var menu = NewMenu();
            menu.Opening += delegate(object o, System.ComponentModel.CancelEventArgs e) { e.Cancel = startList.SelectedItems.Count == 0 || !(startList.SelectedItems[0].Tag is StartupItem); };
            menu.Items.Add("切换开机启动（勾选 / 取消）", null, delegate { var it = SelStart(); if (it != null) ToggleStart(it); });
            menu.Items.Add("打开文件位置", null, delegate { var it = SelStart(); if (it != null) Reveal(it.LnkPath ?? it.Exe); });
            menu.Items.Add("删除失效的启动项", null, delegate { DeleteMissingStart(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("在网上搜索", null, delegate { var it = SelStart(); if (it != null) Process.Start("https://www.bing.com/search?q=" + Uri.EscapeDataString(it.Name + " 开机启动")); });
            foreach (ToolStripItem mi in menu.Items) mi.ForeColor = Theme.Text;
            startList.ContextMenuStrip = menu;

            var wrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), 0, S(14), S(6)), BackColor = Theme.Bg };
            wrap.Controls.Add(startList);
            pageStart.Controls.Add(wrap);
            pageStart.Controls.Add(head);
        }

        StartupItem SelStart()
        {
            return startList.SelectedItems.Count == 0 ? null : startList.SelectedItems[0].Tag as StartupItem;
        }

        async void LoadStart()
        {
            if (startLoading) return;
            startLoading = true;
            int g = ++startGen;
            var appsNow = apps;
            List<StartupItem> list;
            try
            {
                list = await Task.Run(() =>
                {
                    var l = StartupManager.Scan(appsNow);
                    foreach (var it in l)
                        if (!it.Candidate && (it.App == null || it.App.IconImg == null)) it.IconImg = ExeIcon(it.Exe);
                    return l;
                });
            }
            catch (Exception ex) { startLoading = false; status.Text = "读取开机启动项失败：" + ex.Message; return; }
            startLoading = false;
            if (g != startGen) return;
            startItems = list;
            FillStart();
            if (!isBusy)
                status.Text = apps.Count == 0 || !apps.All(a => a.DetailsLoaded)
                    ? "开机启动项已读取。程序信息还在补充中，稍后点「刷新」可以列出更多可加入开机启动的程序。"
                    : "开机启动项已读取。勾选框就是开关：改动立即生效，下次开机按新的设置启动。";
        }

        void FillStart()
        {
            string q = startSearch == null ? "" : startSearch.Box.Text.Trim();
            Func<StartupItem, bool> ok = it => q.Length == 0 || (it.Name + " " + it.Function + " " + it.Publisher + " " + it.Command).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            var on = startItems.Where(i => !i.Candidate && ok(i)).OrderBy(i => i.Missing ? 2 : i.Enabled ? 0 : 1).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var cand = startItems.Where(i => i.Candidate && ok(i)).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            StartupItem keep = SelStart();
            int top = startList.TopItem != null ? startList.TopItem.Index : 0;

            startList.BeginUpdate();
            startList.Items.Clear();
            int enabled = startItems.Count(i => !i.Candidate && i.Enabled && !i.Missing), total = startItems.Count(i => !i.Candidate);
            startList.Items.Add(new ListViewItem(new[] { "", "", "", "", "", "" }) { Tag = "开机启动项  ·  共 " + total + " 个，其中 " + enabled + " 个会在开机时运行" });
            foreach (var it in on) startList.Items.Add(StartRow(it));
            startList.Items.Add(new ListViewItem(new[] { "", "", "", "", "", "" }) { Tag = "其他程序  ·  打勾即加入开机启动（共 " + startItems.Count(i => i.Candidate) + " 个）" });
            foreach (var it in cand) startList.Items.Add(StartRow(it));
            startList.EndUpdate();
            if (keep != null)
                foreach (ListViewItem li in startList.Items)
                    if (li.Tag == keep) { li.Selected = true; li.EnsureVisible(); break; }
            else if (top > 0 && top < startList.Items.Count) try { startList.TopItem = startList.Items[top]; } catch { }
            startList.EmptyText = "没有匹配的程序";
            int missing = startItems.Count(i => i.Missing);
            startSub.Text = "开机时会运行 " + enabled + " 个程序（另有 " + (total - enabled - missing) + " 个已禁用" + (missing > 0 ? "、" + missing + " 个已失效" : "") +
                "）。取消勾选 = 禁止开机启动，随时可勾回；在下面「其他程序」里打勾 = 加入开机启动。";
        }

        ListViewItem StartRow(StartupItem it)
        {
            var li = new ListViewItem(new[] { it.Name, it.StateText, it.Function, it.Publisher, it.Candidate ? "" : it.SourceText, it.Advice });
            li.Tag = it;
            return li;
        }

        void ToggleStart(StartupItem it)
        {
            if (startLoading) return;
            string err;
            string act;
            if (it.Missing) { status.Text = "「" + it.Name + "」要启动的程序已不存在，可以用「删除失效项」删除。"; return; }
            if (it.Candidate)
            {
                err = StartupManager.Add(it);
                act = "已加入开机启动：" + it.Name;
            }
            else if (it.Enabled)
            {
                if (it.Keep && MessageBox.Show(this, "「" + it.Name + "」是驱动、安全、输入或同步类组件。禁止它开机启动后，相关功能可能要手动打开才能用。\r\n\r\n确定禁止它开机启动吗？（随时可以再勾回来）",
                        "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                bool ours = it.AddedByUs;
                err = StartupManager.SetEnabled(it, false);
                act = ours ? "已移除（它是 GeekCleaner 加入的）：" + it.Name : "已禁止开机启动：" + it.Name + "（勾选即可恢复）";
            }
            else
            {
                err = StartupManager.SetEnabled(it, true);
                act = "已恢复开机启动：" + it.Name;
            }
            if (err != null) { MessageBox.Show(this, err, "没有修改", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            FillStart();
            status.Text = act;
        }

        void DeleteMissingStart()
        {
            var miss = startItems.Where(i => i.Missing).ToList();
            if (miss.Count == 0) { MessageBox.Show(this, "没有失效的开机启动项。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            string m = "以下 " + miss.Count + " 个启动项要启动的程序已经不存在：\r\n";
            foreach (var i in miss.Take(10)) m += "\r\n  • " + i.Name + "  →  " + i.Command;
            if (miss.Count > 10) m += "\r\n  …";
            m += "\r\n\r\n删除它们吗？注册表里的值会先备份成 .reg 文件，快捷方式会移入隔离区。";
            if (MessageBox.Show(this, m, "删除失效启动项", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var failed = new List<string>();
            foreach (var i in miss)
            {
                string e = StartupManager.DeleteMissing(i);
                if (e != null) failed.Add(i.Name + "：" + e);
            }
            LoadStart();
            if (failed.Count > 0) MessageBox.Show(this, "部分没有删除：\r\n" + string.Join("\r\n", failed), "结果", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else status.Text = "已删除 " + miss.Count + " 个失效的启动项。";
        }

        // =====================================================================
        //  默认应用页
        // =====================================================================

        void BuildAssoc()
        {
            var head = Head(pageAssoc, "默认应用", assocSub, 132);
            assocSub.Text = "左边选文件格式（点分组标题可整组选中），右边选程序，点「设为默认」。之后在资源管理器、桌面、聊天软件和浏览器下载里双击这类文件，都会用它打开。";

            Btn[] row = {
                Action("设为默认", "", 1, delegate { ApplyAssoc(); }, "把左边选中的格式都设为用右边选中的程序打开"),
                Action("其他程序…", "", 0, delegate { BrowseHandler(); }, "列表里没有想要的程序时，手动选择它的 .exe"),
                Action("恢复上一次", "", 0, delegate { UndoAssoc(); }, "把选中的格式恢复成 GeekCleaner 上一次修改之前的程序"),
                Action("Windows 设置", "", 0, delegate { try { Process.Start("ms-settings:defaultapps"); } catch { } }, "打开 Windows 的“默认应用”设置")
            };
            int x = S(28);
            foreach (Btn b in row) { b.Location = new Point(x, S(88)); head.Controls.Add(b); x += b.Width + S(8); }

            typeList.Dock = DockStyle.Fill;
            typeList.MultiSelect = true;
            typeList.Columns.Add("格式", S(96));
            typeList.Columns.Add("说明", S(180));
            typeList.Columns.Add("现在用什么打开", S(230));
            typeList.FillColumn = 1;
            typeList.EmptyText = "正在读取…";
            typeList.HeaderGetter = li => li.Tag as string;
            typeList.PillColor = (li, col) =>
            {
                var t = li.Tag as FileType;
                if (t == null || col != 2) return Color.Empty;
                return t.CurName == null ? Theme.Warn : Color.Empty;
            };
            typeList.MouseUp += delegate(object o, MouseEventArgs e)
            {
                var hit = typeList.GetItemAt(S(8), e.Y);
                string grp = hit == null ? null : hit.Tag as string;
                if (grp == null) return;
                typeList.BeginUpdate();
                bool on = false;
                foreach (ListViewItem li in typeList.Items)
                {
                    if (li.Tag is string) { on = li == hit; li.Selected = false; continue; }
                    li.Selected = on;
                }
                typeList.EndUpdate();
            };
            typeList.SelectedIndexChanged += delegate { ShowHandlers(); };

            handTitle.Dock = DockStyle.Top;
            handTitle.Height = S(30);
            handTitle.ForeColor = Theme.Sub;
            handTitle.BackColor = Theme.Bg;
            handTitle.TextAlign = ContentAlignment.MiddleLeft;
            handTitle.AutoEllipsis = true;
            handTitle.Text = "先在左边选择文件格式";

            handList.Dock = DockStyle.Fill;
            handList.Columns.Add("程序", S(230));
            handList.Columns.Add("说明", S(104));
            handList.Columns.Add("适用", S(56), HorizontalAlignment.Right);
            handList.FillColumn = 0;
            handList.EmptyText = "先在左边选择文件格式";
            handList.IconGetter = li =>
            {
                var h = li.Tag as Handler;
                if (h == null) return null;
                return (h.IconImg as Image) ?? Theme.LetterIcon(h.Name);
            };
            handList.PillColor = (li, col) =>
            {
                var h = li.Tag as Handler;
                if (h == null || col != 1) return Color.Empty;
                return li.SubItems[1].Text == "当前默认" ? Theme.Accent : Color.Empty;
            };
            handList.DoubleClick += delegate { ApplyAssoc(); };
            handList.SelectedIndexChanged += delegate
            {
                var h = handList.SelectedItems.Count == 1 ? handList.SelectedItems[0].Tag as Handler : null;
                if (h != null && !isBusy) status.Text = h.Name + "   ·   " + (h.Exe ?? h.Aumid ?? "") + (h.Publisher.Length > 0 ? "   ·   " + h.Publisher : "");
            };

            var right = new Panel { Dock = DockStyle.Right, Width = S(440), Padding = new Padding(S(16), 0, 0, 0), BackColor = Theme.Bg };
            right.Controls.Add(handList);
            right.Controls.Add(handTitle);

            var wrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), 0, S(14), S(6)), BackColor = Theme.Bg };
            wrap.Controls.Add(typeList);
            wrap.Controls.Add(right);
            pageAssoc.Controls.Add(wrap);
            pageAssoc.Controls.Add(head);
        }

        List<FileType> SelTypes()
        {
            var l = new List<FileType>();
            foreach (ListViewItem li in typeList.SelectedItems) { var t = li.Tag as FileType; if (t != null) l.Add(t); }
            return l;
        }

        async void LoadAssoc()
        {
            assocLoaded = true;
            Assoc.ResetCache();
            Assoc.ResetExeCache();
            var list = await Task.Run(() =>
            {
                var l = Assoc.Catalog();
                foreach (var t in l) Assoc.Refresh(t);
                return l;
            });
            types = list;
            FillTypes();
            if (!isBusy) status.Text = "已读取 " + types.Count + " 种常用格式的默认程序。" + (Assoc.UcpdActive ? "http、https、.pdf 受 Windows 保护，设置时会打开 Windows 设置页，点一下即可。" : "");
        }

        void FillTypes()
        {
            var keep = new HashSet<string>(SelTypes().Select(t => t.Ext));
            typeList.BeginUpdate();
            typeList.Items.Clear();
            string grp = null;
            foreach (var t in types)
            {
                if (t.Group != grp)
                {
                    grp = t.Group;
                    typeList.Items.Add(new ListViewItem(new[] { "", "", "" }) { Tag = grp });
                }
                string cur = t.CurName ?? "未设置（每次询问）";
                if (Assoc.NeedsSettings(t)) cur += "  🔒";
                var li = new ListViewItem(new[] { t.Ext, t.Desc, cur }) { Tag = t };
                li.Selected = keep.Contains(t.Ext);
                typeList.Items.Add(li);
            }
            typeList.EndUpdate();
            typeList.EmptyText = "没有可显示的格式";
        }

        async void ShowHandlers()
        {
            var sel = SelTypes();
            int g = ++handGen;
            if (sel.Count == 0)
            {
                hands = new List<Handler>();
                handList.Items.Clear();
                handTitle.Text = "先在左边选择文件格式";
                return;
            }
            handTitle.Text = "正在查找能打开 " + string.Join(" ", sel.Take(6).Select(t => t.Ext)) + (sel.Count > 6 ? " …" : "") + " 的程序…";
            var appsNow = apps;
            List<Handler> merged = await Task.Run(() =>
            {
                var map = new Dictionary<string, Handler>();
                foreach (var t in sel)
                    foreach (var h in Assoc.Candidates(t, appsNow))
                    {
                        Handler m;
                        string key = MergeKey(h);
                        if (!map.TryGetValue(key, out m)) { map[key] = h; m = h; }
                        else { foreach (string e in h.Exts) m.Exts.Add(e); if (m.Reg == null && h.Reg != null) m.Reg = h.Reg; }
                    }
                var l = map.Values.ToList();
                foreach (var h in l) h.IconImg = ExeIcon(h.Exe);
                return l;
            });
            if (g != handGen) return;
            var curExes = new HashSet<string>(sel.Where(t => t.CurExe != null).Select(t => t.CurExe), StringComparer.OrdinalIgnoreCase);
            hands = merged.OrderByDescending(h => h.Exe != null && curExes.Contains(h.Exe))
                          .ThenByDescending(h => h.Known ? sel.Count : h.Exts.Count)
                          .ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            FillHandlers(sel);
        }

        /// <summary>资源管理器这类外壳程序会以几个不同的 ProgId 出现（压缩文件夹、归档等），按“程序 + 名称”合成一行。</summary>
        static string MergeKey(Handler h)
        {
            return h.Exe != null && Assoc.HostExe(h.Exe) ? (h.Exe + "|" + h.Name).ToLowerInvariant() : h.Key;
        }

        void FillHandlers(List<FileType> sel)
        {
            var curExes = new HashSet<string>(sel.Where(t => t.CurExe != null).Select(t => t.CurExe), StringComparer.OrdinalIgnoreCase);
            handList.BeginUpdate();
            handList.Items.Clear();
            foreach (var h in hands)
            {
                string note = h.Exe != null && curExes.Contains(h.Exe) ? "当前默认" : h.Browsed ? "手动选择" : h.Reg != null || !h.NeedCreate ? "已登记" : "本机已安装";
                int n = h.Known || h.Browsed ? sel.Count : h.Exts.Count;
                var li = new ListViewItem(new[] { h.Name, note, n + "/" + sel.Count }) { Tag = h };
                handList.Items.Add(li);
            }
            handList.EndUpdate();
            handList.EmptyText = "没有找到能打开这种格式的程序，可以点「其他程序…」手动选择";
            handTitle.Text = "能打开 " + string.Join(" ", sel.Take(6).Select(t => t.Ext)) + (sel.Count > 6 ? " 等 " + sel.Count + " 种格式" : "") + " 的程序（" + hands.Count + " 个）";
        }

        void BrowseHandler()
        {
            if (SelTypes().Count == 0) { MessageBox.Show(this, "请先在左边选择文件格式。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            using (var dlg = new OpenFileDialog { Filter = "程序 (*.exe)|*.exe", Title = "选择用来打开这些文件的程序" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var h = Assoc.FromExe(dlg.FileName);
                h.IconImg = ExeIcon(h.Exe);
                hands.RemoveAll(x => x.Key == h.Key);
                hands.Insert(0, h);
                FillHandlers(SelTypes());
                handList.Items[0].Selected = true;
                handList.Focus();
            }
        }

        void ApplyAssoc()
        {
            var sel = SelTypes();
            var h = handList.SelectedItems.Count == 1 ? handList.SelectedItems[0].Tag as Handler : null;
            if (sel.Count == 0 || h == null) { MessageBox.Show(this, "请在左边选择文件格式，并在右边选择一个程序。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (h.Exe == null && sel.Any(t => !h.Exts.Contains(t.Ext)))
            {
                MessageBox.Show(this, "「" + h.Name + "」是商店应用，只能用于它自己登记过的格式：" + string.Join(" ", h.Exts) + "。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string m = "以后用「" + h.Name + "」打开这些格式：\r\n\r\n  " + string.Join("  ", sel.Select(t => t.Ext)) +
                       "\r\n\r\n在资源管理器、桌面和其他程序里双击这类文件都会用它打开（对当前 Windows 账户生效）。原来的程序会记在 Backups\\default-apps.log，可以用「恢复上一次」改回去。" +
                       "\r\n\r\nWindows 10/11 不允许软件悄悄改默认程序：GeekCleaner 先把「" + h.Name + "」登记好，如果 Windows 还要你确认，会打开 Windows 设置里它的默认应用页，在那里点一下即可。";
            if (MessageBox.Show(this, m, "设为默认", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            var plan = new List<Tuple<FileType, Handler>>();
            foreach (var t in sel)
            {
                // 这种格式自己登记的 ProgId 优先（例如 7-Zip.7z），没有就用主程序新建一个
                Handler use = h;
                if (h.Exe != null && !h.Browsed)
                {
                    var own = Assoc.Candidates(t, apps).FirstOrDefault(c => MergeKey(c) == MergeKey(h) && c.ProgId != null && !c.NeedCreate);
                    if (own == null && Assoc.HostExe(h.Exe)) continue;   // 外壳程序只能用它自己登记过的格式
                    use = own ?? new Handler { Exe = h.Exe, Name = h.Name, Publisher = h.Publisher, NeedCreate = true };
                }
                plan.Add(Tuple.Create(t, use));
            }
            RunAssoc(plan, "设为默认");
        }

        /// <summary>
        /// 逐个格式登记并核实。Windows 已经采用的直接算完成；其余（Windows 要用户确认的、网址协议、受 UCPD 保护的
        /// http、https、.pdf）打开 Windows 设置里该程序的默认应用页，用户确认后再核实一遍。
        /// </summary>
        void RunAssoc(List<Tuple<FileType, Handler>> plan, string title)
        {
            var done = new List<string>();
            var confirm = new List<Tuple<FileType, Handler>>();
            var failed = new List<string>();
            foreach (var p in plan)
            {
                string e = Assoc.Set(p.Item1, p.Item2);
                if (e == null) done.Add(p.Item1.Ext);
                else if (e != Assoc.NeedConfirm) failed.Add(p.Item1.Ext + "：" + e);
                else confirm.Add(p);
            }
            if (confirm.Count > 0)
            {
                // 按程序分组，每个程序打开它在 Windows 设置里的默认应用页
                var pages = confirm.GroupBy(p => Assoc.SettingsUri(p.Item2)).ToList();
                string names = string.Join("、", confirm.Select(p => p.Item2.Name).Distinct());
                string exts = string.Join(" ", confirm.Select(p => p.Item1.Ext));
                foreach (var g in pages) try { Process.Start(g.Key); } catch { }
                MessageBox.Show(this, "Windows 10/11 规定默认程序只能由你在 Windows 里确认（防止软件偷偷改）。\r\n\r\n" +
                    "GeekCleaner 已把「" + names + "」登记好，并打开了 Windows 设置里它的「默认应用」页。请在那里：\r\n" +
                    "  · 点顶部的「设为默认值」（有这个按钮时，一次改完）；或\r\n" +
                    "  · 逐个点下面这些格式：" + exts + "，选「" + names + "」。\r\n\r\n改好后回到这里点「确定」，GeekCleaner 会检查结果。",
                    title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                foreach (var p in confirm)
                {
                    if (Assoc.Effective(p.Item1, p.Item2, p.Item2.ProgId)) done.Add(p.Item1.Ext);
                    else failed.Add(p.Item1.Ext + "：现在仍由「" + (p.Item1.CurName ?? "Windows 询问") + "」打开");
                }
            }
            FillTypes();
            ShowHandlers();
            string r = done.Count > 0 ? "已生效 " + done.Count + " 种格式（Windows 已确认）：" + string.Join(" ", done) : "";
            if (failed.Count > 0) r += (r.Length > 0 ? "\r\n\r\n" : "") + "没有改成：\r\n" + string.Join("\r\n", failed);
            if (r.Length == 0) r = "没有修改。";
            status.Text = done.Count > 0 ? title + "：" + done.Count + " 种格式已生效。" : "没有修改。";
            MessageBox.Show(this, r, title, MessageBoxButtons.OK, failed.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        void UndoAssoc()
        {
            var sel = SelTypes();
            if (sel.Count == 0) { MessageBox.Show(this, "请先在左边选择要恢复的格式。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            var plan = new List<Tuple<FileType, Handler>>();
            foreach (var t in sel)
            {
                string prev = Assoc.Previous(t.Ext);
                var h = prev == null ? null : Assoc.HandlerFor(prev);
                if (h != null) plan.Add(Tuple.Create(t, h));
            }
            if (plan.Count == 0) { MessageBox.Show(this, "选中的格式没有 GeekCleaner 修改过的记录。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            string m = "恢复成修改之前的程序：\r\n";
            foreach (var p in plan) m += "\r\n  " + p.Item1.Ext + "  →  " + p.Item2.Name;
            if (MessageBox.Show(this, m, "恢复上一次", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            RunAssoc(plan, "恢复上一次");
        }
    }
}
