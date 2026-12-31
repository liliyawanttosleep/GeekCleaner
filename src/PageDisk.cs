using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>空间页：左边是类型和新旧分布（点一下就看对应的文件），右边逐级查看文件夹、大文件和建议。</summary>
    partial class MainForm
    {
        readonly Panel pageDisk = new Panel();
        PageHead diskHead;
        Btn diskScan, diskUp;
        readonly AnalysisView diskView = new AnalysisView();
        readonly DarkList diskList = new DarkList();
        readonly Crumbs diskPath = new Crumbs();
        readonly List<Chip> diskModes = new List<Chip>();
        SearchBox diskSearch;
        DiskStats disk;
        int diskMode;
        FNode node;                                     // 正在看的文件夹；null 表示几个磁盘的根
        List<FNode> diskFolders = new List<FNode>();
        List<FileStat> diskFiles = new List<FileStat>();
        List<object> diskRows = new List<object>();     // 列表里的 FNode 和 FileStat，从大到小
        object DiskAt(int i) { return i >= 0 && i < diskRows.Count ? diskRows[i] : null; }
        List<Suggestion> suggestions = new List<Suggestion>();

        void BuildDisk()
        {
            diskHead = new PageHead(L.T("磁盘空间"), "");
            diskScan = new Btn(L.T("重新检查"), null, 0);
            diskScan.Click += delegate { ToggleScan(); };
            diskGo = Action(L.T("打开"), null, 1, delegate { DiskOpen(); }, null);
            diskTo = Action(L.T("去清理"), null, 0, delegate { if (diskToDo != null) diskToDo(); }, null);
            diskMove = Action(L.T("搬到其他磁盘"), null, 0, delegate { MoveFiles(DiskSelFiles()); }, null);
            diskBin = Action(L.T("移到恢复区"), null, 0, delegate { QuarantineDiskFiles(); }, null);
            diskHead.Buttons(diskGo, diskTo, diskBin, diskMove, diskScan);
            diskList.SelectedIndexChanged += delegate { DiskButtons(); };
            diskList.VirtualItemsSelectionRangeChanged += delegate { DiskButtons(); };

            var bar = new Panel { Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Bg, Width = S(900) };
            int x = S(28);
            DriveChipsInto(bar, ref x, S(2));

            string[] modes = { L.T("文件夹"), L.T("文件"), L.T("可以腾出") };
            x = S(28) + S(400) + S(24);
            for (int i = 0; i < modes.Length; i++)
            {
                var c = new Chip(modes[i]) { Radio = true, Checked = i == 0, Tag = i, Location = new Point(x, S(2)) };
                c.Changed += delegate(object o, EventArgs e) { SetDiskMode((int)((Chip)o).Tag); };
                diskModes.Add(c);
                bar.Controls.Add(c);
                x += c.Width + S(6);
            }
            diskSearch = new SearchBox(L.T("搜索文件名"));
            diskSearch.SetBounds(bar.Width - S(210) - S(22), S(0), S(210), S(32));
            diskSearch.List = diskList;
            diskSearch.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            diskSearch.Box.TextChanged += delegate
            {
                if (diskMode != 1 && diskSearch.Box.Text.Trim().Length > 0) SetDiskMode(1); else if (diskMode == 1) FillDisk();
            };
            bar.Controls.Add(diskSearch);

            diskView.Dock = DockStyle.Left;
            diskView.Width = S(400);
            diskView.Picked += delegate { if (diskMode != 1) SetDiskMode(1); else FillDisk(); };

            diskList.Dock = DockStyle.Fill;
            diskList.VirtualMode = true;
            diskList.MultiSelect = true;
            diskList.RowHeight(S(46));
            diskList.RetrieveVirtualItem += DiskItem;
            diskList.SubGetter = DiskSub;
            diskList.PillInk = true;
            diskList.BarGetter = (li, col) => col == 1 && diskMode == 0 ? Share(li.Tag) : -1;
            diskList.PillColor = (li, col) =>
            {
                var f = li.Tag as FileStat;
                var s = li.Tag as Suggestion;
                return f != null && col == 1 && diskMode == 1 ? FileCats.Colors[f.Cat] : s != null && col == 1 ? LevelColors[s.Level] : Color.Empty;
            };
            diskList.DoubleClick += delegate { DiskOpen(); };
            diskList.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) DiskOpen(); else if (e.KeyCode == Keys.Back) DiskUp();
            };
            diskList.ContextMenuStrip = PopMenu(() => !isBusy && diskList.SelectedIndices.Count > 0,
                L.T("打开所在位置"), (Action)delegate { string p = DiskSelPaths().FirstOrDefault(); if (p != null) Reveal(p); },
                L.T("搬到其他磁盘…"), (Action)delegate { MoveFiles(DiskSelFiles()); },
                L.T("移到恢复区"), (Action)QuarantineDiskFiles);
            diskList.ContextMenuStrip.Opening += delegate { bool file = DiskSelFiles().Count > 0; for (int k = 1; k < 3; k++) diskList.ContextMenuStrip.Items[k].Visible = file; };

            var top = new Panel { Dock = DockStyle.Top, Height = S(36), BackColor = Theme.Bg, Width = S(500) };
            diskUp = new Btn(L.T("上一级"), null, 0) { Small = true, Height = S(28) };
            diskUp.Click += delegate { DiskUp(); };
            diskUp.Location = new Point(0, 0);
            diskPath.SetBounds(0, S(3), top.Width, S(22));
            diskPath.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            top.Controls.Add(diskUp);
            top.Controls.Add(diskPath);

            var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(S(24), 0, 0, 0) };
            right.Controls.Add(diskList);
            right.Controls.Add(top);
            var wrap = Wrap();
            wrap.Controls.Add(right);
            wrap.Controls.Add(diskView);
            pageDisk.Controls.Add(wrap);
            pageDisk.Controls.Add(bar);
            pageDisk.Controls.Add(diskHead);
            SetDiskMode(0);
        }

        Btn diskGo, diskMove, diskBin, diskTo;
        Action diskToDo;

        /// <summary>选中文件或建议后，才出现能对它做的操作。</summary>
        void DiskButtons()
        {
            bool any = diskList.SelectedIndices.Count > 0;
            int at = any ? diskList.SelectedIndices[0] : -1;
            var dir = diskMode == 0 ? DiskAt(at) as FNode : null;
            bool go = any && diskMode == 2 || dir != null;
            if (go) diskGo.Say(dir != null ? L.T("打开") : L.T("去处理"));
            if (diskGo.Visible != go) diskHead.Toggle(diskGo, go);
            diskToDo = null;
            string todo = dir == null ? null : FolderAction(dir, out diskToDo);
            if (todo != null) diskTo.Say(todo);
            if (diskTo.Visible != (todo != null)) diskHead.Toggle(diskTo, todo != null);
            bool file = any && DiskSelFiles().Count > 0;
            if (diskMove.Visible != file) { diskHead.Toggle(diskMove, file); diskHead.Toggle(diskBin, file); }
        }

        /// <summary>这个文件夹有更合适的处理办法时返回按钮文字：程序文件夹去卸载，旧的 Windows、回收站这类去清理。</summary>
        string FolderAction(FNode n, out Action go)
        {
            go = null;
            if (n.Parent == null) return null;
            string path = n.Path.TrimEnd('\\');
            var a = AppAt(path);
            if (a != null) { go = delegate { SelectApp(a); }; return L.T("去卸载"); }
            if (scan == null) return null;
            foreach (var c in scan.Junk)
            {
                long in_ = c.Items.Where(i => i.RecycleDrive != null ? path.Equals(i.RecycleDrive.TrimEnd('\\') + "\\$Recycle.Bin", StringComparison.OrdinalIgnoreCase) : Util.IsUnder(i.FsPath, path) || string.Equals(i.FsPath, path, StringComparison.OrdinalIgnoreCase)).Sum(i => i.Size);
                if (in_ < n.Size / 2 || in_ < 1L << 20) continue;
                string name = c.Name;
                go = delegate { OpenJunk(name); };
                return L.T("去清理");
            }
            return null;
        }

        AppEntry AppAt(string path) { return apps.FirstOrDefault(x => x.InstallLocation != null && !x.LocationGuessed && string.Equals(x.InstallLocation.TrimEnd('\\'), path, StringComparison.OrdinalIgnoreCase)); }

        /// <summary>占上一级文件夹的比例；最外层是磁盘的已用比例。</summary>
        float Share(object tag)
        {
            var n = tag as FNode;
            var f = tag as FileStat;
            if (n != null && n.Parent == null) { var p = disk.Parts.First(x => x.Tree == n); return (float)(1 - (double)p.Free / Math.Max(1, p.Total)); }
            double all = node == null ? disk.Used : node.Size;
            return n == null && f == null ? -1 : (float)((n != null ? n.Size : f.Size) / Math.Max(1.0, all));
        }

        /// <summary>从最外层到正在看的文件夹。</summary>
        List<FNode> Trail()
        {
            var l = new List<FNode>();
            for (var n = node; n != null; n = n.Parent) l.Insert(0, n);
            return l;
        }

        void SetDiskMode(int m)
        {
            diskMode = m;
            foreach (Chip c in diskModes) c.Checked = (int)c.Tag == m;
            if (m != 1) { diskView.Clear(); if (diskSearch.Box.Text.Length > 0) diskSearch.Box.Text = ""; }
            diskList.SetCount(0);
            diskList.FillColumn = -1;
            diskList.Columns.Clear();
            diskList.Columns.Add(m == 0 ? L.T("文件夹") : m == 1 ? L.T("1 MB 以上的文件和全部文档") : L.T("内容"), S(300));
            if (m == 0) diskList.Columns.Add(L.T("占比"), S(150));
            else diskList.Columns.Add(m == 1 ? L.T("类型") : L.T("把握"), S(92));
            diskList.Columns.Add(L.T("大小"), S(96), HorizontalAlignment.Right);
            diskList.FillColumn = 0;
            FillDisk();
        }

        void FillDisk()
        {
            int n = 0;
            string path = "";
            Action<int> jump = null;
            string[] parts = null;
            if (disk != null && diskMode == 0)
            {
                diskFolders = node != null ? node.Kids ?? new List<FNode>() : disk.Parts.Select(p => p.Tree).OrderByDescending(t => t.Size).ToList();
                // 直接放在这个文件夹里的大文件也列出来，否则大小对不上
                string here = node == null ? null : node.Path.TrimEnd('\\');
                diskFiles = here == null ? new List<FileStat>() : disk.Files.Where(f => f.Path.Length > here.Length && f.Path[here.Length] == '\\' && f.Path.LastIndexOf('\\') == here.Length && f.Path.StartsWith(here, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Size).ToList();
                n = diskFolders.Count + diskFiles.Count;
                diskRows = diskFolders.Cast<object>().Concat(diskFiles.Cast<object>()).OrderByDescending(x => x is FNode ? ((FNode)x).Size : ((FileStat)x).Size).ToList();
                if (node == null) path = L.T("双击，或选中后点「打开」，看里面有什么");
                else
                {
                    var trail = Trail();
                    parts = (disk.Parts.Count > 1 ? new[] { L.T("全部磁盘") } : new string[0]).Concat(trail.Select(t => t.Parent == null ? L.DriveCap(t.Name) : t.Name)).ToArray();
                    int skip = disk.Parts.Count > 1 ? 1 : 0;
                    jump = delegate(int i) { node = i < skip ? null : trail[i - skip]; FillDisk(); };
                }
            }
            else if (disk != null && diskMode == 1)
            {
                int z = diskView.Current;
                string q = diskSearch.Box.Text.Trim();
                IEnumerable<FileStat> v = disk.Files;
                if (z >= 0) v = v.Where(f => f.Cat == z);
                if (diskView.Age >= 0) v = v.Where(f => AnalysisView.InAge(f, diskView.Age));
                if (q.Length > 0) v = v.Where(f => f.Path.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
                diskFiles = v.ToList();
                n = diskFiles.Count;
                diskRows = diskFiles.Cast<object>().ToList();
                path = (z < 0 ? L.T("全部类型") : AnalysisView.NameOf(z)) + (diskView.Age >= 0 ? "  ·  " + AnalysisView.NameOf(100 + diskView.Age) : "") + "  ·  " + L.F("{0} 个，{1}", n.ToString("N0"), OverviewView.Short(diskFiles.Sum(f => f.Size)));
            }
            else if (disk != null)
            {
                n = suggestions.Count;
                long sure = suggestions.Where(s => s.Level < 2).Sum(s => s.Size), maybe = suggestions.Where(s => s.Level == 2).Sum(s => s.Size);
                path = L.F("建议清理 {0}", OverviewView.Short(sure)) + (maybe > 0 ? L.F("；另有 {0} 要你自己判断", OverviewView.Short(maybe)) : "");
            }
            bool up = diskMode == 0 && node != null;
            diskUp.Visible = up;
            diskPath.Left = up ? diskUp.Right + S(10) : 0;
            diskPath.Width = diskPath.Parent.Width - diskPath.Left;
            diskPath.Set(parts ?? new[] { path }, jump);
            diskList.EmptyText = disk == null ? "" : diskMode == 0 ? L.T("里面没有子文件夹和 1 MB 以上的文件") : diskMode == 1 ? L.T("没有匹配的文件") : L.T("没有需要处理的内容");
            diskList.SetCount(n);
            DiskButtons();
            diskList.Fit();
        }

        static readonly Dictionary<string, string> FolderNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "Windows", L.T("Windows 系统，不要手动删除") }, { "Program Files", L.T("安装的程序，请用卸载") }, { "Program Files (x86)", L.T("安装的程序（32 位），请用卸载") },
            { "ProgramData", L.T("程序共用的数据") }, { "Users", L.T("每个账户的个人文件和程序数据") }, { "AppData", L.T("程序的设置、缓存和数据") }, { "Local", L.T("程序在本机的数据和缓存") }, { "Roaming", L.T("程序的设置") }, { "LocalLow", L.T("程序的低权限数据") },
            { "$Recycle.Bin", L.T("回收站") }, { "System Volume Information", L.T("系统还原点") }, { "Recovery", L.T("Windows 恢复文件") }, { "Windows.old", L.T("旧的 Windows，可以在清理页删除") },
            { "WinSxS", L.T("Windows 组件，不要手动删除") }, { "Installer", L.T("程序的安装和卸载信息，不要手动删除") }, { "System32", L.T("Windows 核心文件，不要动") }, { "SoftwareDistribution", L.T("Windows 更新的下载内容") },
            { "steamapps", L.T("Steam 游戏，请在 Steam 里卸载") }, { "SteamLibrary", L.T("Steam 游戏库，请在 Steam 里管理") }, { "Downloads", L.T("浏览器下载的文件") }, { "Documents", L.T("文档") }, { "Desktop", L.T("桌面") }, { "Pictures", L.T("图片") }, { "Videos", L.T("视频") }, { "Music", L.T("音乐") },
            { "node_modules", L.T("代码项目的依赖包，可以重新下载") }, { ".git", L.T("代码的历史记录，不要删除") }, { "WeChat Files", L.T("微信的聊天文件") }, { "xwechat_files", L.T("微信的聊天文件") }, { "Tencent Files", L.T("QQ 的聊天文件") },
            { "Temp", L.T("临时文件") }, { "Cache", L.T("缓存") }, { Quarantine.FolderName, L.T("GeekCleaner 恢复区，到期自动删除") }
        };

        string DiskSub(ListViewItem li)
        {
            var f = li.Tag as FileStat;
            if (f != null) return FolderOf(f.Path) + "  ·  " + f.Modified.ToString("yyyy-MM-dd");
            var s = li.Tag as Suggestion;
            if (s != null) return s.Detail;
            var n = li.Tag as FNode;
            if (n == null) return null;
            string note;
            if (n.Parent == null) note = L.F("剩 {0}", OverviewView.Short(disk.Parts.First(p => p.Tree == n).Free));
            else if (!FolderNotes.TryGetValue(n.Name, out note))
            {
                var a = AppAt(n.Path);
                note = a == null ? null : a.Name;
            }
            return (note == null ? "" : note + "  ·  ") + L.F("{0} 个文件", n.Files.ToString("N0"));
        }

        void DiskItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            int i = e.ItemIndex;
            string[] c = { "", "", "" };
            object tag = null;
            var n = disk != null && diskMode != 2 ? DiskAt(i) as FNode : null;
            var f = disk != null && diskMode != 2 ? DiskAt(i) as FileStat : null;
            if (n != null)
            {
                c = new[] { n.Parent == null ? L.DriveCap(n.Name) : n.Name, Pct(Share(n)), Util.FormatSize(n.Size) };
                tag = n;
            }
            else if (f != null)
            {
                c = new[] { NameOf(f.Path), diskMode == 0 ? Pct(Share(f)) : FileCats.Names[f.Cat], Util.FormatSize(f.Size) };
                tag = f;
            }
            else if (disk != null && diskMode == 2 && i < suggestions.Count)
            {
                var s = suggestions[i];
                c = new[] { s.Title, Advisor.LevelNames[s.Level], s.Size > 0 ? Util.FormatSize(s.Size) : "" };
                tag = s;
            }
            e.Item = new ListViewItem(c) { Tag = tag };
        }

        static string Pct(float v) { return v < 0.001f ? "<0.1%" : (100 * v).ToString(v < 0.1f ? "0.0" : "0") + "%"; }

        async void DiskOpen()
        {
            if (disk == null || diskList.SelectedIndices.Count == 0) return;
            int i = diskList.SelectedIndices[0];
            var file = DiskAt(i) as FileStat;
            if (diskMode != 2 && file != null) Reveal(file.Path);
            else if (diskMode == 2 && i < suggestions.Count)
            {
                var s = suggestions[i];
                if (s.Kind == 0) OpenJunk(((JunkCategory)s.Ref).Name);
                else if (s.Kind == 1) SelectApp((AppEntry)s.Ref);
                else if (s.Kind == 2) Reveal((string)s.Ref);
                else Dlg.Info(this, s.Title, s.Detail);
            }
            else if (diskMode == 0 && DiskAt(i) is FNode)
            {
                var n = (FNode)DiskAt(i);
                if (n.Kids == null && n.Depth >= DiskScan.TreeDepth)
                {
                    diskPath.Set(new[] { L.T("正在计算…") }, null);
                    await Task.Run(() => { try { DiskScan.Expand(n, CancellationToken.None); } catch { } });
                    if (diskMode != 0) return;
                }
                node = n;
                FillDisk();
                if (diskFolders.Count + diskFiles.Count > 0) diskList.SelectedIndices.Add(0);
            }
        }

        void DiskUp()
        {
            if (diskMode != 0 || node == null) return;
            var from = node;
            node = node.Parent;
            if (node == null && disk.Parts.Count == 1) node = disk.Parts[0].Tree;
            FillDisk();
            int i = diskRows.IndexOf(from);
            if (i >= 0) { diskList.SelectedIndices.Add(i); diskList.EnsureVisible(i); }
        }

        List<FileStat> DiskSelFiles()
        {
            var l = new List<FileStat>();
            if (diskMode != 2) foreach (int i in diskList.SelectedIndices) { var f = DiskAt(i) as FileStat; if (f != null) l.Add(f); }
            return l;
        }

        IEnumerable<string> DiskSelPaths()
        {
            foreach (int i in diskList.SelectedIndices)
                if (diskMode != 2 && DiskAt(i) != null) yield return DiskAt(i) is FNode ? ((FNode)DiskAt(i)).Path : ((FileStat)DiskAt(i)).Path;
                else if (diskMode == 2 && i < suggestions.Count && suggestions[i].Kind == 2) yield return (string)suggestions[i].Ref;
        }

        /// <summary>可以由用户直接搬走或隔离的文件：不在系统、程序、游戏和代码项目里。</summary>
        static bool Personal(FileStat f) { return (f.Ctx == 0 || f.Ctx == 2) && (f.Area == DiskStats.AUser || f.Area == DiskStats.AOther) && f.Cat != FileCats.System && f.Cat != FileCats.Game; }

        async void QuarantineDiskFiles()
        {
            var sel = DiskSelFiles();
            var ok = sel.Where(Personal).ToList();
            if (ok.Count == 0) { Dlg.Info(this, L.T("不能这样删除"), sel.Count == 0 ? L.T("文件夹里可能有程序正在用的内容，不能整个处理。双击进去，选择具体的文件。") : L.T("选中的文件属于系统、程序、游戏或代码项目。不需要的程序请到「卸载软件」里卸载，旧的 Windows 在「清理垃圾」里删。")); return; }
            string text = string.Join("\n", ok.Take(6).Select(f => L.F("· {0}　{1}", NameOf(f.Path), OverviewView.Short(f.Size))).ToArray()) + (ok.Count > 6 ? "\n· " + L.F("还有 {0} 个", ok.Count - 6) : "") +
                          (ok.Count < sel.Count ? "\n\n" + L.F("另有 {0} 个属于程序、游戏或代码项目，不会处理。", sel.Count - ok.Count) : "") + "\n\n" + L.F("{0} 天内可以恢复，之后自动删除并释放空间。", Quarantine.RetainDays);
            if (ok.Any(f => f.Cat == 9)) text = L.T("里面有虚拟机磁盘：删除会丢失虚拟机里的全部内容。") + "\n\n" + text;
            if (!Dlg.Ask(this, L.F("把 {0} 个文件移到恢复区？", ok.Count), text, L.T("移到恢复区"), true)) return;
            Change(L.T("正在移动…"));
            var done = new List<KeyValuePair<string, long>>();
            await Task.Run(delegate
            {
                var q = Quarantine.Begin(L.T("手动选择的文件"));
                foreach (var f in ok) if (File.Exists(f.Path) && q.Move(f.Path, f.Size)) done.Add(new KeyValuePair<string, long>(f.Path, f.Size));
                if (done.Count > 0) q.Finish(null); else q.Discard();
            });
            SetBusy(false, L.F("已移到恢复区 {0} 个", done.Count) + (done.Count < ok.Count ? L.F("，{0} 个正在使用，没有移动", ok.Count - done.Count) : ""));
            Forget(done);
            ScanChanged();
        }

        void RebuildDisk()
        {
            disk = scan == null ? null : DiskStats.Combine(scan.Drives.Where(d => driveOn.Contains(d.Root)).ToList());
            diskView.Stats = disk;
            suggestions = disk == null ? new List<Suggestion>() : Advisor.Build(disk, scan.Junk, apps);
            node = disk != null && disk.Parts.Count == 1 ? disk.Parts[0].Tree : null;
            FillDisk();
        }

        void UpdateDiskHead()
        {
            if (scanning) { diskHead.Set(L.T("正在检查磁盘"), scanPct > 0 ? scanPct + "%" : "", Checking); return; }
            if (disk == null) { diskHead.Set(L.T("还没有检查磁盘"), "", scanNote.Length > 0 ? scanNote : L.T("点「检查」看清空间用在哪里。")); return; }
            string name = disk.Parts.Count == 1 ? L.DriveCap(disk.Root) : L.F("{0} 个磁盘", disk.Parts.Count);
            long was = scan.Junk.Where(c => c.Name == L.T("旧的 Windows")).SelectMany(c => c.Items).Where(i => disk.Parts.Any(p => i.OnDrive(p.Root))).Sum(i => i.Size);
            var use = Enumerable.Range(0, FileCats.Count).Where(i => i != FileCats.Unread).Select(i => new KeyValuePair<string, long>(FileCats.Names[i], disk.CatSize[i] - (i == FileCats.System ? was : 0))).ToList();
            use.Add(new KeyValuePair<string, long>(L.T("旧的 Windows"), was));     // 可以删，和正在用的系统分开说
            var top = use.OrderByDescending(i => i.Value).Take(2).ToList();
            long old = disk.AgeSize[3] + disk.AgeSize[4];
            diskHead.Set(L.F("{0}还剩", name), OverviewView.Short(disk.Free), L.F("最占空间的是{0}{1}{2}", string.Join(L.T(" 和"), top.Select(i => i.Key + " " + OverviewView.Short(i.Value)).ToArray()), (old > 0 ? L.F("；一年以上没改动的有 {0}", OverviewView.Short(old)) : ""), (L.En ? "." : L.T("。"))));
            diskHead.AccentColor = disk.Free < disk.Total / 10 ? Theme.Warn : Theme.Accent;
        }
    }
}
