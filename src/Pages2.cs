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
            startHead = new PageHead("开机启动", "");
            startSearch = new SearchBox("搜索名称、用途或公司");
            startSearch.Width = S(210);
            startSearch.List = startList;
            startSearch.Box.TextChanged += delegate { FillStart(); };
            startClear = Action("删除失效项", null, 1, delegate { DeleteMissingStart(); }, "要启动的程序已经不存在；删除前先备份");
            var more = More(
                "重新读取\tF5", (Action)LoadStart,
                "打开任务管理器", (Action)delegate { try { Process.Start("taskmgr.exe", "/0 /startup"); } catch { } });
            startHead.Buttons(startClear, more, startSearch);
            startHead.Toggle(startClear, false);

            startList.Dock = DockStyle.Fill;
            startList.RowHeight(S(46));
            startList.Columns.Add("程序", S(330));
            startList.Columns.Add("状态", S(92));
            startList.Columns.Add("启动方式", S(150));
            startList.Columns.Add("建议", S(230));
            startList.FillColumn = 0;
            startList.EmptyText = "正在读取…";
            startList.HeaderGetter = li => li.Tag as string;
            startList.SubGetter = li => { var it = li.Tag as StartupItem; return it == null ? null : (it.App != null && !it.Candidate && it.App.Name != it.Name ? it.Name + "  ·  " : "") + (it.Function.Length > 0 ? it.Function : it.Publisher.Length > 0 ? it.Publisher : it.Command); };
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
                status.Text = it.Command;
            };
            startList.DoubleClick += delegate { var it = SelStart(); if (it != null) ToggleStart(it); };

            startList.ContextMenuStrip = PopMenu(() => SelStart() != null,
                "打开或关闭开机启动", (Action)delegate { ToggleStart(SelStart()); },
                "打开所在位置", (Action)delegate { var it = SelStart(); Reveal(it.LnkPath ?? it.Exe); },
                "在网上搜索", (Action)delegate { Open("https://www.bing.com/search?q=" + Uri.EscapeDataString(SelStart().Name + " 开机启动")); });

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
            catch (Exception ex) { startLoading = false; status.Text = "读取开机启动项失败：" + ex.Message; return; }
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
            if (on.Count > 0) startList.Items.Add(new ListViewItem(new[] { "", "", "", "" }) { Tag = "已登记的启动项  ·  " + on.Count + " 个" });
            foreach (var it in on) startList.Items.Add(StartRow(it));
            if (svc.Count > 0) startList.Items.Add(new ListViewItem(new[] { "", "", "", "" }) { Tag = "后台服务和驱动  ·  " + svc.Count + " 个" });
            foreach (var it in svc) startList.Items.Add(StartRow(it));
            if (cand.Count > 0) startList.Items.Add(new ListViewItem(new[] { "", "", "", "" }) { Tag = "其他程序，勾选后开机启动  ·  " + cand.Count + " 个" });
            foreach (var it in cand) startList.Items.Add(StartRow(it));
            startList.EndUpdate();
            startList.EmptyText = "没有匹配的程序";
            startList.Fit();
            UpdateStartHead();
        }

        void UpdateStartHead()
        {
            int on = startItems.Count(i => !i.Candidate && !i.IsService && i.Enabled && !i.Missing), off = startItems.Count(i => !i.Candidate && !i.Enabled && !i.Missing);
            int miss = startItems.Count(i => i.Missing), can = startItems.Count(i => !i.Candidate && !i.IsService && i.Enabled && !i.Missing && !i.Keep && !i.Locked);
            startHead.Set("开机时会运行", on + " 个程序", (can > 0 ? "其中 " + can + " 个可以关掉。" : "") + "已禁用 " + off + " 个" + (miss > 0 ? "，失效 " + miss + " 个" : "") + "。取消勾选就不再开机启动，随时可以勾回来。");
            startHead.Toggle(startClear, miss > 0);
        }

        static string[] StartCells(StartupItem it) { return new[] { it.App != null ? it.App.Name : it.Name, it.StateText, it.Candidate ? "" : it.SourceText, it.Advice }; }

        ListViewItem StartRow(StartupItem it) { return new ListViewItem(StartCells(it)) { Tag = it }; }

        void ToggleStart(StartupItem it)
        {
            if (startLoading) return;
            string err;
            string act;
            if (it.Missing) { status.Text = "「" + it.Name + "」要启动的程序已不存在，请用「删除失效项」。"; return; }
            if (it.IsService)
            {
                if (Dlg.Ask(this, "在 Windows 服务里更改", "「" + it.Name + "」是后台服务。直接关掉可能让它的程序不能用；不需要这个程序时，卸载会把服务一起移除。", "打开 Windows 服务", false)) Open("services.msc");
                return;
            }
            if (it.Candidate)
            {
                err = StartupManager.Add(it);
                act = "已加入开机启动：" + it.Name;
            }
            else if (it.Enabled)
            {
                if (it.Keep && !Dlg.Ask(this, "不让「" + it.Name + "」开机启动？", "它是驱动、安全、输入或同步类组件，关掉后相关功能可能要手动打开才能用。随时可以勾回来。", "关掉", true)) return;
                bool ours = it.AddedByUs;
                err = StartupManager.SetEnabled(it, false);
                act = ours ? "已移除：" + it.Name : "已禁用：" + it.Name;
            }
            else
            {
                err = StartupManager.SetEnabled(it, true);
                act = "已恢复开机启动：" + it.Name;
            }
            if (err != null) { Dlg.Info(this, "没有修改", err); return; }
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
            if (!Dlg.Ask(this, "删除 " + miss.Count + " 个失效的启动项？", string.Join("\n", miss.Take(10).Select(i => "· " + i.Name + "　" + i.Command).ToArray()) + (miss.Count > 10 ? "\n· …" : "") + "\n\n要启动的程序已经不存在。删除后可以在隔离区恢复。", "删除", false)) return;
            var failed = new List<string>();
            foreach (var i in miss)
            {
                string e = StartupManager.DeleteMissing(i);
                if (e != null) failed.Add(i.Name + "：" + e);
            }
            LoadStart();
            if (failed.Count > 0) Dlg.Info(this, "有 " + failed.Count + " 个没有删除", string.Join("\n", failed));
            else status.Text = "已删除 " + miss.Count + " 个失效的启动项。";
        }

        // =====================================================================
        //  默认应用页
        // =====================================================================

        void BuildAssoc()
        {
            assocHead = new PageHead("默认应用", "左边选文件格式，右边选程序。");
            var set = Action("设为默认", null, 1, delegate { ApplyAssoc(); }, null);
            set.Can = () => handList.SelectedIndices.Count > 0;
            set.Enabled = false;
            var other = Action("其他程序…", null, 0, delegate { BrowseHandler(); }, "列表里没有时，手动选择 .exe");
            var more = More(
                "恢复上一次的程序", (Action)UndoAssoc,
                "打开 Windows 设置", (Action)delegate { Open("ms-settings:defaultapps"); },
                "重新读取\tF5", (Action)LoadAssoc);
            assocHead.Buttons(set, other, more);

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
            handTitle.Text = "";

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
            assocHead.Lead = "左边选文件格式，右边选程序。" + (none > 0 ? "有 " + none + " 种还没有默认程序。" : "");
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
                string cur = t.CurName ?? "未设置";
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
                handTitle.Text = "";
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
            handList.EmptyText = "没有找到，可以点「其他程序…」";
            handTitle.Text = "能打开 " + string.Join(" ", sel.Take(6).Select(t => t.Ext)) + (sel.Count > 6 ? " 等 " + sel.Count + " 种格式" : "") + " 的程序（" + hands.Count + " 个）";
        }

        void BrowseHandler()
        {
            if (SelTypes().Count == 0) { Dlg.Info(this, "先选文件格式", "在左边点一种格式；点分组标题可以整组选中。"); return; }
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
            if (sel.Count == 0 || h == null) { Dlg.Info(this, "还没有选好", "在左边选文件格式，再在右边选一个程序。"); return; }
            if (h.Exe == null && sel.Any(t => !h.Exts.Contains(t.Ext)))
            {
                Dlg.Info(this, "「" + h.Name + "」打不开其中一些格式", "它是商店应用，只支持：" + string.Join(" ", h.Exts) + "。");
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
                Dlg.Choose(this, "请在 Windows 设置里点一下", "Windows 规定默认程序要由你本人确认。「" + names + "」的设置页已经打开：\n\n· 有「设为默认值」就点它；\n· 没有就逐个点这些格式，选「" + names + "」：" + exts + "\n\n改好后点下面的按钮，会检查是否生效。", false, "改好了，检查");
                foreach (var p in confirm)
                {
                    if (Assoc.Effective(p.Item1, p.Item2, p.Item2.ProgId)) done.Add(p.Item1.Ext);
                    else failed.Add(p.Item1.Ext + "：现在仍由「" + (p.Item1.CurName ?? "Windows 询问") + "」打开");
                }
            }
            FillTypes();
            ShowHandlers();
            status.Text = done.Count > 0 ? title + "：" + string.Join(" ", done) + " 已生效" : failed.Count > 0 ? "" : "没有修改";
            if (failed.Count > 0) Dlg.Info(this, "有 " + failed.Count + " 种格式没有改成", string.Join("\n", failed));
        }

        void UndoAssoc()
        {
            var sel = SelTypes();
            if (sel.Count == 0) { Dlg.Info(this, "先选文件格式", "在左边选择要恢复的格式。"); return; }
            var plan = new List<Tuple<FileType, Handler>>();
            foreach (var t in sel)
            {
                string prev = Assoc.Previous(t.Ext);
                var h = prev == null ? null : Assoc.HandlerFor(prev);
                if (h != null) plan.Add(Tuple.Create(t, h));
            }
            if (plan.Count == 0) { Dlg.Info(this, "不用恢复", "选中的格式没有在这里改过。"); return; }
            if (!Dlg.Ask(this, "恢复成原来的程序？", string.Join("\n", plan.Select(p => "· " + p.Item1.Ext + "　" + p.Item2.Name).ToArray()), "恢复", false)) return;
            RunAssoc(plan, "恢复上一次");
        }
    }
}
