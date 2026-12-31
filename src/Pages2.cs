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
        PageHead startHead, assocHead;
        Btn startClear;
        SearchBox startSearch;
        List<StartupItem> startItems = new List<StartupItem>();
        bool startLoading;
        int startGen;

        // 默认应用页
        readonly DarkList typeList = new DarkList(), handList = new DarkList();
        readonly Label handTitle = new Label();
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

        // =====================================================================
        //  开机启动页
        // =====================================================================

        void BuildStart()
        {
            startHead = new PageHead(L.T("开机启动"), "");
            startSearch = new SearchBox(L.T("搜索名称、用途或公司"));
            startSearch.Width = S(210);
            startSearch.List = startList;
            startSearch.Box.TextChanged += delegate { FillStart(); };
            startClear = Action(L.T("删除失效项"), null, 1, delegate { DeleteMissingStart(); }, L.T("要启动的程序已经不存在；删除前先备份"));
            var more = More(
                L.T("重新读取\tF5"), (Action)LoadStart,
                L.T("打开任务管理器"), (Action)delegate { try { Process.Start("taskmgr.exe", "/0 /startup"); } catch { } });
            startHead.Buttons(startClear, more, startSearch);
            startHead.Toggle(startClear, false);

            startList.Dock = DockStyle.Fill;
            startList.RowHeight(S(46));
            startList.Columns.Add(L.T("程序"), S(330));
            startList.Columns.Add(L.T("状态"), S(92));
            startList.Columns.Add(L.T("启动方式"), S(150));
            startList.Columns.Add(L.T("建议"), S(230));
            startList.FillColumn = 0;
            startList.EmptyText = L.T("正在读取…");
            startList.HeaderGetter = li => li.Tag as string;
            startList.SubGetter = li => { var it = li.Tag as StartupItem; return it == null ? null : (it.App != null && !it.Candidate && it.App.Name != it.Name ? it.Name + "  ·  " : "") + (it.Function.Length > 0 ? it.Function : it.Publisher.Length > 0 ? it.Publisher : it.Command); };
            startList.CheckGetter = li => { var it = li.Tag as StartupItem; return it != null && !it.Candidate && it.Enabled && !it.Missing; };
            startList.CheckToggle = li => { var it = li.Tag as StartupItem; if (it != null) BeginInvoke((Action)delegate { ToggleStart(it); }); };     // 等鼠标按下处理完再弹窗，否则列表会一直等松开、键盘失灵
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
                status.Text = it.Command;
            };
            startList.DoubleClick += delegate { var it = SelStart(); if (it != null) BeginInvoke((Action)delegate { ToggleStart(it); }); };     // 等鼠标按下处理完再弹窗，否则列表会一直等松开、键盘失灵

            startList.ContextMenuStrip = PopMenu(() => SelStart() != null,
                L.T("打开或关闭开机启动"), (Action)delegate { ToggleStart(SelStart()); },
                L.T("打开所在位置"), (Action)delegate { var it = SelStart(); Reveal(it.LnkPath ?? it.Exe); },
                L.T("在网上搜索"), (Action)delegate { Open("https://www.bing.com/search?q=" + Uri.EscapeDataString(L.F("{0} 开机启动", SelStart().Name))); });

            var wrap = Wrap();
            wrap.Controls.Add(startList);
            pageStart.Controls.Add(wrap);
            pageStart.Controls.Add(startHead);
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
            catch (Exception ex) { startLoading = false; status.Text = L.F("读取开机启动项失败：{0}", ex.Message); return; }
            startLoading = false;
            if (g != startGen) return;
            startItems = list;
            FillStart();
        }

        void FillStart()
        {
            string q = startSearch.Box.Text.Trim();
            Func<StartupItem, bool> ok = it => q.Length == 0 || (it.Name + " " + (it.App != null ? it.App.Name : "") + " " + it.Function + " " + it.Publisher + " " + it.Command).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            var svc = startItems.Where(i => i.IsService && ok(i)).OrderBy(i => i.App != null ? i.App.Name : i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var on = startItems.Where(i => !i.Candidate && !i.IsService && ok(i)).OrderBy(i => i.Missing ? 0 : i.Enabled ? 1 : 2).ThenBy(i => i.Keep).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var cand = startItems.Where(i => i.Candidate && ok(i)).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            startList.BeginUpdate();
            startList.Items.Clear();
            if (on.Count > 0) startList.Items.Add(new ListViewItem(new[] { "", "", "", "" }) { Tag = L.F("已登记的启动项  ·  {0} 个", on.Count) });
            foreach (var it in on) startList.Items.Add(StartRow(it));
            if (svc.Count > 0) startList.Items.Add(new ListViewItem(new[] { "", "", "", "" }) { Tag = L.F("后台服务和驱动  ·  {0} 个", svc.Count) });
            foreach (var it in svc) startList.Items.Add(StartRow(it));
            if (cand.Count > 0) startList.Items.Add(new ListViewItem(new[] { "", "", "", "" }) { Tag = L.F("其他程序，勾选后开机启动  ·  {0} 个", cand.Count) });
            foreach (var it in cand) startList.Items.Add(StartRow(it));
            startList.EndUpdate();
            startList.EmptyText = L.T("没有匹配的程序");
            startList.Fit();
            UpdateStartHead();
        }

        void UpdateStartHead()
        {
            int on = startItems.Count(i => !i.Candidate && !i.IsService && i.Enabled && !i.Missing), off = startItems.Count(i => !i.Candidate && !i.Enabled && !i.Missing);
            int miss = startItems.Count(i => i.Missing), can = startItems.Count(i => !i.Candidate && !i.IsService && i.Enabled && !i.Missing && !i.Keep && !i.Locked);
            startHead.Set(L.T("开机时会运行"), L.F("{0} 个程序", on), L.F("{0}已禁用 {1} 个{2}。取消勾选就不再开机启动，随时可以勾回来。", (can > 0 ? L.F("其中 {0} 个可以关掉。", can) : ""), off, (miss > 0 ? L.F("，失效 {0} 个", miss) : "")));
            startHead.Toggle(startClear, miss > 0);
        }

        static string[] StartCells(StartupItem it) { return new[] { it.App != null ? it.App.Name : it.Name, it.StateText, it.Candidate ? "" : it.SourceText, it.Advice }; }

        ListViewItem StartRow(StartupItem it) { return new ListViewItem(StartCells(it)) { Tag = it }; }

        void ToggleStart(StartupItem it)
        {
            if (startLoading) return;
            string err;
            string act;
            if (it.Missing) { status.Text = L.F("「{0}」要启动的程序已不存在，请用「删除失效项」。", it.Name); return; }
            if (it.IsService)
            {
                // 可疑程序的后台服务：直接带去卸载，不让用户自己去 Windows 服务里找
                AppEntry sus = it.App != null ? (it.App.Suspect != null ? it.App : null) : it.Hidden ? apps.FirstOrDefault(a => a.Suspect != null) : null;
                if (sus != null)
                {
                    if (Dlg.Ask(this, L.F("「{0}」是可疑的后台服务", it.Name), it.App != null ? L.F("它属于「{0}」。卸载这个程序时会一起清除。", sus.Name) : L.F("电脑里有可疑程序「{0}」，这个服务可能和它有关。卸载时会找出并列出相关的服务。", sus.Name), L.T("去卸载"), false)) SelectApp(sus);
                    return;
                }
                if (Dlg.Ask(this, L.T("在 Windows 服务里更改"), L.F("「{0}」是后台服务。直接关掉可能让它的程序不能用；不需要这个程序时，卸载会把服务一起移除。", it.Name), L.T("打开 Windows 服务"), false)) Open("services.msc");
                return;
            }
            if (it.Candidate)
            {
                err = StartupManager.Add(it);
                act = L.F("已加入开机启动：{0}", it.Name);
            }
            else if (it.Enabled)
            {
                if (it.Keep && !Dlg.Ask(this, L.F("不让「{0}」开机启动？", it.Name), L.T("它是驱动、安全、输入或同步类组件，关掉后相关功能可能要手动打开才能用。随时可以勾回来。"), L.T("关掉"), true)) return;
                bool ours = it.AddedByUs;
                err = StartupManager.SetEnabled(it, false);
                act = ours ? L.F("已移除：{0}", it.Name) : L.F("已禁用：{0}", it.Name);
            }
            else
            {
                err = StartupManager.SetEnabled(it, true);
                act = L.F("已恢复开机启动：{0}", it.Name);
            }
            if (err != null) { Dlg.Info(this, L.T("没有修改"), err); return; }
            // 只更新这一行，不重新排序：行留在原处，方便马上改回来
            foreach (ListViewItem li in startList.Items)
                if (li.Tag == it) { string[] c = StartCells(it); for (int i = 0; i < c.Length; i++) li.SubItems[i].Text = c[i]; }
            startList.Invalidate();
            UpdateStartHead();
            status.Text = act;
        }

        void DeleteMissingStart()
        {
            var miss = startItems.Where(i => i.Missing).ToList();
            if (miss.Count == 0) return;
            if (!Dlg.Ask(this, L.F("删除 {0} 个失效的启动项？", miss.Count), L.F("{0}\n\n要启动的程序已经不存在。删除后可以在恢复区恢复。", string.Join("\n", miss.Take(10).Select(i => L.F("· {0}　{1}", i.Name, i.Command)).ToArray()) + (miss.Count > 10 ? "\n· …" : "")), L.T("删除"), false)) return;
            var failed = new List<string>();
            foreach (var i in miss)
            {
                string e = StartupManager.DeleteMissing(i);
                if (e != null) failed.Add(L.F("{0}：{1}", i.Name, e));
            }
            LoadStart();
            if (failed.Count > 0) Dlg.Info(this, L.F("有 {0} 个没有删除", failed.Count), string.Join("\n", failed));
            else status.Text = L.F("已删除 {0} 个失效的启动项。", miss.Count);
        }

        // =====================================================================
        //  默认应用页
        // =====================================================================

        void BuildAssoc()
        {
            assocHead = new PageHead(L.T("默认应用"), L.T("左边选文件格式，右边选程序。"));
            var set = Action(L.T("设为默认"), null, 1, delegate { ApplyAssoc(); }, null);
            set.Can = () => handList.SelectedIndices.Count > 0;
            set.Enabled = false;
            var other = Action(L.T("其他程序…"), null, 0, delegate { BrowseHandler(); }, L.T("列表里没有时，手动选择 .exe"));
            var more = More(
                L.T("恢复上一次的程序"), (Action)UndoAssoc,
                L.T("打开 Windows 设置"), (Action)delegate { Open("ms-settings:defaultapps"); },
                L.T("重新读取\tF5"), (Action)LoadAssoc);
            assocHead.Buttons(set, other, more);

            typeList.Dock = DockStyle.Fill;
            typeList.MultiSelect = true;
            typeList.Columns.Add(L.T("格式"), S(96));
            typeList.Columns.Add(L.T("说明"), S(180));
            typeList.Columns.Add(L.T("现在用什么打开"), S(230));
            typeList.FillColumn = 1;
            typeList.EmptyText = L.T("正在读取…");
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
            handTitle.Text = "";

            handList.Dock = DockStyle.Fill;
            handList.Columns.Add(L.T("程序"), S(230));
            handList.Columns.Add(L.T("说明"), S(104));
            handList.Columns.Add(L.T("适用"), S(72), HorizontalAlignment.Right);
            handList.FillColumn = 0;
            handList.EmptyText = L.T("先在左边选择文件格式");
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
                return li.SubItems[1].Text == L.T("当前默认") ? Theme.Accent : Color.Empty;
            };
            handList.DoubleClick += delegate { ApplyAssoc(); };
            handList.SelectedIndexChanged += delegate
            {
                var h = handList.SelectedItems.Count == 1 ? handList.SelectedItems[0].Tag as Handler : null;
                set.Enabled = !isBusy && set.Can();
                if (h != null && !isBusy) status.Text = h.Exe ?? h.Aumid ?? "";
            };

            var right = new Panel { Dock = DockStyle.Right, Width = S(440), Padding = new Padding(S(16), 0, 0, 0), BackColor = Theme.Bg };
            right.Controls.Add(handList);
            right.Controls.Add(handTitle);

            var wrap = Wrap();
            wrap.Controls.Add(typeList);
            wrap.Controls.Add(right);
            pageAssoc.Controls.Add(wrap);
            pageAssoc.Controls.Add(assocHead);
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
            int none = types.Count(t => t.CurName == null);
            assocHead.Lead = L.F("左边选文件格式，右边选程序。{0}", (none > 0 ? L.F("有 {0} 种还没有默认程序。", none) : ""));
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
                string cur = t.CurName ?? L.T("未设置");
                if (Assoc.NeedsSettings(t)) cur += "  🔒";
                var li = new ListViewItem(new[] { t.Ext, t.Desc, cur }) { Tag = t };
                li.Selected = keep.Contains(t.Ext);
                typeList.Items.Add(li);
            }
            typeList.EndUpdate();
            typeList.EmptyText = L.T("没有可显示的格式");
        }

        async void ShowHandlers()
        {
            var sel = SelTypes();
            int g = ++handGen;
            if (sel.Count == 0)
            {
                hands = new List<Handler>();
                handList.Items.Clear();
                handTitle.Text = "";
                return;
            }
            handTitle.Text = L.F("正在查找能打开 {0}{1} 的程序…", string.Join(" ", sel.Take(6).Select(t => t.Ext)), (sel.Count > 6 ? " …" : ""));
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
                string note = h.Exe != null && curExes.Contains(h.Exe) ? L.T("当前默认") : h.Browsed ? L.T("手动选择") : h.Reg != null || !h.NeedCreate ? L.T("已登记") : L.T("本机已安装");
                int n = h.Known || h.Browsed ? sel.Count : h.Exts.Count;
                var li = new ListViewItem(new[] { h.Name, note, n + "/" + sel.Count }) { Tag = h };
                handList.Items.Add(li);
            }
            handList.EndUpdate();
            handList.EmptyText = L.T("没有找到，可以点「其他程序…」");
            handTitle.Text = L.F("能打开 {0}{1} 的程序（{2} 个）", string.Join(" ", sel.Take(6).Select(t => t.Ext)), (sel.Count > 6 ? L.F(" 等 {0} 种格式", sel.Count) : ""), hands.Count);
        }

        void BrowseHandler()
        {
            if (SelTypes().Count == 0) { Dlg.Info(this, L.T("先选文件格式"), L.T("在左边点一种格式；点分组标题可以整组选中。")); return; }
            using (var dlg = new OpenFileDialog { Filter = L.T("程序 (*.exe)|*.exe"), Title = L.T("选择用来打开这些文件的程序") })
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
            if (sel.Count == 0 || h == null) { Dlg.Info(this, L.T("还没有选好"), L.T("在左边选文件格式，再在右边选一个程序。")); return; }
            if (h.Exe == null && sel.Any(t => !h.Exts.Contains(t.Ext)))
            {
                Dlg.Info(this, L.F("「{0}」打不开其中一些格式", h.Name), L.F("它是商店应用，只支持：{0}。", string.Join(" ", h.Exts)));
                return;
            }
            // 可以随时恢复，不再单独确认；Windows 要用户确认的会在下一步说明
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
            RunAssoc(plan, L.T("设为默认"));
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
                else if (e != Assoc.NeedConfirm) failed.Add(L.F("{0}：{1}", p.Item1.Ext, e));
                else confirm.Add(p);
            }
            if (confirm.Count > 0)
            {
                // 按程序分组，每个程序打开它在 Windows 设置里的默认应用页
                var pages = confirm.GroupBy(p => Assoc.SettingsUri(p.Item2)).ToList();
                string names = string.Join(L.T("、"), confirm.Select(p => p.Item2.Name).Distinct());
                string exts = string.Join(" ", confirm.Select(p => p.Item1.Ext));
                foreach (var g in pages) try { Process.Start(g.Key); } catch { }
                Dlg.Choose(this, L.T("请在 Windows 设置里点一下"), L.F("Windows 规定默认程序要由你本人确认。「{0}」的设置页已经打开：\n\n· 有「设为默认值」就点它；\n· 没有就逐个点这些格式，选「{1}」：{2}\n\n改好后点下面的按钮，会检查是否生效。", names, names, exts), false, L.T("改好了，检查"));
                foreach (var p in confirm)
                {
                    if (Assoc.Effective(p.Item1, p.Item2, p.Item2.ProgId)) done.Add(p.Item1.Ext);
                    else failed.Add(L.F("{0}：现在仍由「{1}」打开", p.Item1.Ext, (p.Item1.CurName ?? L.T("Windows 询问"))));
                }
            }
            FillTypes();
            ShowHandlers();
            status.Text = done.Count > 0 ? L.F("{0}：{1} 已生效", title, string.Join(" ", done)) : failed.Count > 0 ? "" : L.T("没有修改");
            if (failed.Count > 0) Dlg.Info(this, L.F("有 {0} 种格式没有改成", failed.Count), string.Join("\n", failed));
        }

        void UndoAssoc()
        {
            var sel = SelTypes();
            if (sel.Count == 0) { Dlg.Info(this, L.T("先选文件格式"), L.T("在左边选择要恢复的格式。")); return; }
            var plan = new List<Tuple<FileType, Handler>>();
            foreach (var t in sel)
            {
                string prev = Assoc.Previous(t.Ext);
                var h = prev == null ? null : Assoc.HandlerFor(prev);
                if (h != null) plan.Add(Tuple.Create(t, h));
            }
            if (plan.Count == 0) { Dlg.Info(this, L.T("不用恢复"), L.T("选中的格式没有在这里改过。")); return; }
            if (!Dlg.Ask(this, L.T("恢复成原来的程序？"), string.Join("\n", plan.Select(p => L.F("· {0}　{1}", p.Item1.Ext, p.Item2.Name)).ToArray()), L.T("恢复"), false)) return;
            RunAssoc(plan, L.T("恢复上一次"));
        }
    }
}
