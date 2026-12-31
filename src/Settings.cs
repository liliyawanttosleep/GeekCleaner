using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>每页第一次打开时的三步说明。点「知道了」后不再出现，按 F1 或标题右边的问号可以再看。</summary>
    class GuideBar : Flat
    {
        readonly string[] steps;
        readonly Btn ok;

        public GuideBar(string[] steps, Action close)
        {
            this.steps = steps;
            Dock = DockStyle.Top;
            Height = Theme.S(56);
            AccessibleName = string.Join(" ", steps);
            ok = new Btn(L.T("知道了"), null, 0) { Small = true, Height = Theme.S(28) };
            ok.Click += delegate { close(); };
            Controls.Add(ok);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (ok != null) ok.Location = new Point(Width - Theme.S(40) - ok.Width, Theme.S(8)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int x = Theme.S(28), h = Theme.S(44), right = ok.Left - Theme.S(16);
            Theme.FillRound(g, Theme.Mix(Theme.Bg, Theme.Accent2, 0.10f), new RectangleF(x, 0, Width - Theme.S(56), h), Theme.S(10));
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            x += Theme.S(14);
            int gap = Theme.S(16), dot = Theme.S(20), tx = Theme.S(28);
            var need = steps.Select(s => TextRenderer.MeasureText(g, s, Theme.Ui, Size.Empty, fl).Width + tx + gap).ToArray();
            int room = right - x, sum = need.Sum();
            for (int i = 0; i < steps.Length; i++)
            {
                int w = sum <= room ? need[i] : (int)((long)need[i] * room / sum);     // 放不下时按比例分，文字折成两行
                Theme.FillRound(g, Theme.Accent2, new RectangleF(x, (h - dot) / 2f, dot, dot), dot / 2f);
                TextRenderer.DrawText(g, (i + 1).ToString(), Theme.UiBold, new Rectangle(x, (h - dot) / 2, dot + 1, dot), Theme.OnAccent, fl | TextFormatFlags.HorizontalCenter);
                var r = new Rectangle(x + tx, 0, w - tx - gap / 2, h);
                if (sum <= room) TextRenderer.DrawText(g, steps[i], Theme.Ui, r, Theme.Text, fl | TextFormatFlags.SingleLine);
                else
                {
                    var size = TextRenderer.MeasureText(g, steps[i], Theme.Small, new Size(r.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                    r.Y = Math.Max(0, (h - size.Height) / 2);
                    TextRenderer.DrawText(g, steps[i], Theme.Small, r, Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                }
                x += w;
            }
        }
    }

    /// <summary>设置页，以及切换主题、语言时的处理。</summary>
    partial class MainForm
    {
        readonly Panel pageSet = new Panel();
        readonly GuideBar[] guides = new GuideBar[9];
        readonly Btn[] helps = new Btn[9];

        static readonly string[][] GuideText = {
            null,
            new[] { L.T("检查完分成三档"), L.T("「放心清理」已经勾好，直接点「清理」"), L.T("另外两档点开看看，再决定") },
            new[] { L.T("勾选不要的软件"), L.T("点「卸载」"), L.T("留下的残留一起清掉，恢复区里能找回") },
            new[] { L.T("选中文件夹点「打开」，一层层找到大文件"), L.T("选中文件，搬走或移到恢复区"), L.T("点左边的类型或时间可以筛选") },
            new[] { L.T("先选要做什么：归类、去重或搬走"), L.T("看清单，不想动的取消勾选"), L.T("点右上角的绿色按钮，之后还能放回") },
            new[] { L.T("取消勾选，就不再开机启动"), L.T("拿不准时看「建议」"), L.T("随时可以勾回来") },
            new[] { L.T("左边选文件格式"), L.T("右边选程序"), L.T("点「设为默认」") },
            new[] { L.T("清除的内容先放在这里"), L.T("后悔了，选中后点「恢复」"), L.T("到期自动删除，释放空间") },
            null
        };

        void AddGuide(int page, PageHead head)
        {
            if (GuideText[page] == null) return;
            var h = helps[page] = new Btn("", "\uE897", 3);
            h.AccessibleName = L.T("这页怎么用");
            tips.SetToolTip(h, L.T("这页怎么用（F1）"));
            h.Click += delegate { ShowGuide(page, true); };
            head.Corner(h);
            var bar = guides[page] = new GuideBar(GuideText[page], delegate { ShowGuide(page, false); });
            pages[page].Controls.Add(bar);
            pages[page].Controls.SetChildIndex(bar, pages[page].Controls.IndexOf(head));     // 紧跟在标题下面
            bar.Visible = !Prefs.Seen("p" + page);
            head.Toggle(h, !bar.Visible);
        }

        void ShowGuide(int page, bool on)
        {
            if (guides[page] == null) return;
            guides[page].Visible = on;
            heads[page].Toggle(helps[page], !on);
            Prefs.MarkSeen("p" + page, !on);
        }

        PageHead[] heads;
        PageHead setHead;
        int setY;
        Panel setBody;

        void BuildSettings()
        {
            setHead = new PageHead(L.T("设置"), L.T("改动立即保存。"));
            setBody = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, AutoScroll = true };
            setBody.HandleCreated += delegate { Theme.DarkScroll(setBody); };
            setY = S(4);
            SetSection(L.T("外观"));
            SetRow(L.T("主题"), L.T("跟随系统时，会和 Windows 一起切换"), "theme", "auto", new[] { "auto", "light", "dark" }, new[] { L.T("跟随系统"), L.T("浅色"), L.T("深色") }, delegate { ApplyTheme(); });
            SetRow(L.T("语言 / Language"), L.T("切换后会重新打开窗口"), "lang", "auto", new[] { "auto", "zh", "en" }, new[] { L.T("跟随系统"), L.T("简体中文"), "English" }, delegate { Relaunch(); });
            SetRow(L.T("文字大小"), L.T("切换后会重新打开窗口"), "size", "100", new[] { "100", "112", "125" }, new[] { L.T("标准"), L.T("大"), L.T("特大") }, delegate { Relaunch(); });
            SetSection(L.T("清理"));
            SetRow(L.T("打开软件时检查磁盘"), L.T("只读取，不改动文件；关掉后由你点「检查」"), "scan", "1", new[] { "1", "0" }, new[] { L.T("自动"), L.T("手动") }, null);
            SetRow(L.T("清除的内容保留多久"), L.T("这段时间里可以在恢复区找回，到期自动删除"), "keep", "7", new[] { "7", "15", "30" }, new[] { L.T("7 天"), L.T("15 天"), L.T("30 天") }, delegate { LoadQuar(); });
            SetSection(L.T("帮助"));
            SetButton(L.T("每页的使用说明"), L.T("第一次打开时显示的三步说明"), L.T("重新显示"), delegate { for (int i = 0; i < guides.Length; i++) ShowGuide(i, true); setHead.Lead = L.T("已重新显示。"); });
            SetButton("GeekCleaner " + Application.ProductVersion.Substring(0, 3), L.T("免费、开源，不联网上传任何内容"), L.T("查看新版本"), delegate { Open("https://github.com/liliyawanttosleep/GeekCleaner/releases"); });
            pageSet.Controls.Add(setBody);
            pageSet.Controls.Add(setHead);
        }

        void SetSection(string t)
        {
            setBody.Controls.Add(new Label { Text = t, Font = Theme.UiBold, ForeColor = Theme.Text, UseMnemonic = false, Bounds = new Rectangle(S(28), setY + S(6), S(400), S(24)) });
            setY += S(38);
        }

        Panel SetLine(string title, string sub)
        {
            var p = new Panel { BackColor = Theme.Panel, Bounds = new Rectangle(S(28), setY, S(820), S(62)), TabIndex = setY };
            p.Paint += delegate(object o, PaintEventArgs e)
            {
                e.Graphics.Clear(Theme.Bg);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRound(e.Graphics, Theme.Panel, new RectangleF(0, 0, p.Width - 1, p.Height - 1), S(10));
                const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
                int w = p.Controls.Cast<Control>().Min(c => c.Left) - S(32);
                TextRenderer.DrawText(e.Graphics, title, Theme.Ui, new Rectangle(S(18), S(10), w, S(22)), Theme.Text, fl);
                TextRenderer.DrawText(e.Graphics, sub, Theme.Small, new Rectangle(S(18), S(32), w, S(20)), Theme.Sub, fl);
            };
            setBody.Controls.Add(p);
            setY += S(70);
            return p;
        }

        void SetRow(string title, string sub, string key, string def, string[] vals, string[] names, Action changed)
        {
            var p = SetLine(title, sub);
            var chips = new List<Chip>();
            string cur = Prefs.Get(key, def);
            if (!vals.Contains(cur)) cur = def;
            int x = p.Width - S(16);
            for (int i = vals.Length - 1; i >= 0; i--)
            {
                var c = new Chip(names[i]) { Radio = true, Checked = vals[i] == cur, Tag = vals[i], TabIndex = i, AccessibleName = title + " " + names[i] };
                x -= c.Width;
                c.Location = new Point(x, (p.Height - c.Height) / 2);
                x -= S(6);
                c.Changed += delegate(object o, EventArgs e)
                {
                    string v = (string)((Chip)o).Tag, old = Prefs.Get(key, def);
                    if (!SetAllowed(key, v)) { ((Chip)o).Checked = false; return; }
                    foreach (var k in chips) k.Checked = k == o;
                    if (v == old) return;
                    Prefs.Set(key, v);
                    if (changed != null) changed();
                };
                chips.Add(c);
                p.Controls.Add(c);
            }
        }

        void SetButton(string title, string sub, string text, Action a)
        {
            var p = SetLine(title, sub);
            var b = new Btn(text, null, 0) { Small = true, Height = S(30) };
            b.Location = new Point(p.Width - S(16) - b.Width, (p.Height - b.Height) / 2);
            b.Click += delegate { a(); };
            p.Controls.Add(b);
        }

        /// <summary>有些改动要先满足条件：正在处理文件时不能重开窗口；缩短保留时间会让旧内容提前到期。</summary>
        bool SetAllowed(string key, string v)
        {
            if ((key == "lang" || key == "size") && isBusy) { Dlg.Info(this, L.T("先等当前操作完成"), L.T("切换后窗口会重新打开。")); return false; }
            if (key == "keep")
            {
                int days = int.Parse(v), n = 0;
                try { n = Quarantine.List().Count(b => b.AgeDays >= days); } catch { }
                if (n > 0 && !Dlg.Ask(this, L.F("改成保留 {0} 天？", v), L.F("恢复区里有 {0} 批已经超过 {1} 天，下次打开软件时会永久删除。", n, v), L.F("改成 {0} 天", v), true)) return false;
            }
            return true;
        }

        /// <summary>换主题不用重开窗口：把控件上记着的旧颜色换成新颜色，再整体重画。</summary>
        void ApplyTheme()
        {
            var swap = Theme.Use(Prefs.Get("theme", "auto"));
            if (swap == null) return;
            Recolor(this, swap);
            foreach (var m in menus) { m.BackColor = Theme.Panel; m.ForeColor = Theme.Text; foreach (ToolStripItem i in m.Items) i.ForeColor = Theme.Text; }
            Theme.DarkTitle(this);
            UpdateHome();
            resView.Rebuild();
            Invalidate(true);
        }

        static void Recolor(Control c, Dictionary<int, Color> swap)
        {
            Color n;
            if (swap.TryGetValue(c.BackColor.ToArgb(), out n)) c.BackColor = n;
            if (swap.TryGetValue(c.ForeColor.ToArgb(), out n)) c.ForeColor = n;
            var h = c as PageHead;
            if (h != null) { Color was = h.AccentColor; if (swap.TryGetValue(was.ToArgb(), out n)) h.AccentColor = n; }
            if (c is ListView || c is ListBox || c is Canvas || c is TextBox || c is Panel && ((Panel)c).AutoScroll) if (c.IsHandleCreated) Theme.DarkScroll(c);
            foreach (Control k in c.Controls) Recolor(k, swap);
        }

        void SystemThemeChanged(object o, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (e.Category != Microsoft.Win32.UserPreferenceCategory.General || Prefs.Get("theme", "auto") != "auto") return;
            // 有对话框开着时等它关掉再换，免得同一个窗口里新旧颜色混在一起
            try { BeginInvoke((Action)delegate { if (Application.OpenForms.Cast<Form>().Any(f => f.Modal)) themeDue = true; else ApplyTheme(); }); } catch { }
        }

        bool themeDue;

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (!themeDue || Application.OpenForms.Cast<Form>().Any(f => f.Modal)) return;
            themeDue = false;
            ApplyTheme();
        }

        /// <summary>语言和文字大小要重建整个界面：打开新窗口，停在同一页，再关掉自己。权限会带过去，不会再次询问。</summary>
        void Relaunch()
        {
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            try { Process.Start(Application.ExecutablePath, "--at " + side.Selected + " " + (b.X + b.Width / 2) + " " + (b.Y + b.Height / 2) + (WindowState == FormWindowState.Maximized ? " max" : "")); }
            catch (Exception ex) { Dlg.Info(this, L.T("没有重新打开"), L.F("设置已经保存，下次打开软件时生效。\n{0}", ex.Message)); return; }
            if (scanning) scanCts.Cancel();
            Close();
        }

        /// <summary>重新打开后回到原来的页面和位置。</summary>
        public void ReopenAt(string[] a)
        {
            int p, x, y;
            if (a.Length < 4 || !int.TryParse(a[1], out p) || !int.TryParse(a[2], out x) || !int.TryParse(a[3], out y) || p < 0 || p >= pages.Length) return;
            StartPosition = FormStartPosition.Manual;
            var area = Screen.FromPoint(new Point(x, y)).WorkingArea;
            Location = new Point(Math.Max(area.X, Math.Min(area.Right - Width, x - Width / 2)), Math.Max(area.Y, Math.Min(area.Bottom - Height, y - Height / 2)));
            if (a.Length > 4 && a[4] == "max") WindowState = FormWindowState.Maximized;
            Go(p);
        }
    }
}
