using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>用键盘操作时才显示焦点框；一动鼠标就收起。</summary>
    class KeyNavFilter : IMessageFilter
    {
        public static bool On;
        public bool PreFilterMessage(ref Message m)
        {
            bool was = On;
            if (m.Msg == 0x100 && ((int)m.WParam == 9 || (int)m.WParam >= 37 && (int)m.WParam <= 40)) On = true;
            else if (m.Msg == 0x201) On = false;
            if (was != On && Form.ActiveForm != null) Form.ActiveForm.Invalidate(true);
            return false;
        }
    }

    /// <summary>每页顶部：一句关键结论（可带强调色的数字）、一行说明、右侧按钮。</summary>
    class PageHead : Flat
    {
        string title = "", accent = "", lead = "";
        public Color AccentColor = Theme.Accent;
        readonly List<Control> right = new List<Control>();

        public PageHead(string title, string lead)
        {
            Dock = DockStyle.Top;
            Height = Theme.S(92);
            BackColor = Theme.Bg;
            Set(title, "", lead);
        }

        public void Set(string t, string a, string l)
        {
            title = t; accent = a ?? ""; lead = l ?? "";
            AccessibleName = title + accent;
            Invalidate();
        }

        public string Lead { get { return lead; } set { lead = value ?? ""; Invalidate(); } }

        /// <summary>从右往左排列。</summary>
        public void Buttons(params Control[] cs)
        {
            foreach (var c in cs) { right.Add(c); Controls.Add(c); c.VisibleChanged += delegate { Arrange(); }; c.SizeChanged += delegate { Arrange(); }; }
            for (int i = 0; i < right.Count; i++) right[i].TabIndex = right.Count - i;
            Arrange();
        }

        int edge;
        void Arrange()
        {
            int x = Width - Theme.S(28);
            foreach (var c in right)
            {
                if (!Shown(c)) continue;
                x -= c.Width;
                c.Location = new Point(x, Theme.S(24) + (Theme.S(34) - c.Height) / 2);
                x -= Theme.S(8);
            }
            edge = x;
            Invalidate();
        }

        // Control.Visible 在页面隐藏时总是 false，所以用自己的标记判断按钮是否要显示
        readonly HashSet<Control> off = new HashSet<Control>();
        bool Shown(Control c) { return !off.Contains(c); }
        public void Toggle(Control c, bool on) { if (on) off.Remove(c); else off.Add(c); c.Visible = on; Arrange(); }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int x = Theme.S(28), w = Math.Max(10, edge - x - Theme.S(8));
            int tw = Math.Min(w, TextRenderer.MeasureText(g, title, Theme.Title, Size.Empty, fl & ~TextFormatFlags.EndEllipsis).Width);
            TextRenderer.DrawText(g, title, Theme.Title, new Rectangle(x, Theme.S(18), tw + 2, Theme.S(36)), Theme.Text, fl);
            if (accent.Length > 0) TextRenderer.DrawText(g, accent, Theme.Title, new Rectangle(x + tw + Theme.S(7), Theme.S(18), Math.Max(1, w - tw), Theme.S(36)), AccentColor, fl);
            TextRenderer.DrawText(g, lead, Theme.Ui, new Rectangle(x + 1, Theme.S(54), w, Theme.S(22)), Theme.Sub, fl);
        }
    }

    /// <summary>深色对话框，代替系统的白色弹窗。按钮写明动作；Esc 取消，Tab 切换，回车执行当前按钮。</summary>
    class Dlg : Form
    {
        int result = -1;

        Dlg(string title, string text, string[] buttons, int mainKind, int focus)
        {
            Text = title;
            Font = Theme.Ui;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            KeyPreview = true;
            HandleCreated += delegate { Theme.DarkTitle(this); };

            int w = Theme.S(520), pad = Theme.S(26), tw = w - 2 * pad;
            const TextFormatFlags fl = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
            text = (text ?? "").Replace("\r\n", "\n").Trim().Replace("\n", "\r\n");
            int th = TextRenderer.MeasureText(text, Theme.Ui, new Size(tw - Theme.S(6), 0), fl).Height + Theme.S(6);
            int max = Theme.S(380);
            var head = new Label { Text = title, Font = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold), AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Bounds = new Rectangle(pad, Theme.S(20), tw, Theme.S(30)) };
            Controls.Add(head);
            int y = Theme.S(58);
            if (th <= max)
                Controls.Add(new Label { Text = text, ForeColor = Theme.Sub, UseMnemonic = false, Bounds = new Rectangle(pad, y, tw, th) });
            else
            {
                var box = new TextBox { Text = text, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Bg, ForeColor = Theme.Sub, ScrollBars = ScrollBars.Vertical, TabStop = false, Bounds = new Rectangle(pad, y, tw, max) };
                box.HandleCreated += delegate { Theme.DarkScroll(box); };
                Controls.Add(box);
                th = max;
            }
            y += th + Theme.S(18);
            int x = w - pad;
            var bs = new List<Btn>();
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                int k = i;
                var b = new Btn(buttons[i], null, i == buttons.Length - 1 ? mainKind : 0) { TabIndex = i };
                x -= b.Width;
                b.Location = new Point(x, y);
                x -= Theme.S(8);
                b.Click += delegate { result = k; DialogResult = DialogResult.OK; };
                bs.Insert(0, b);
                Controls.Add(b);
            }
            ClientSize = new Size(w, y + Theme.S(34) + Theme.S(20));
            Shown += delegate { bs[focus].Focus(); };
            KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { result = -1; DialogResult = DialogResult.Cancel; } };
        }

        /// <summary>返回按下的按钮序号；Esc 或关闭窗口返回 -1。最后一个按钮是主要动作。</summary>
        public static int Choose(IWin32Window owner, string title, string text, bool danger, params string[] buttons)
        {
            using (var d = new Dlg(title, text, buttons, danger ? 2 : 1, danger ? 0 : buttons.Length - 1)) { d.ShowDialog(owner); return d.result; }
        }

        public static bool Ask(IWin32Window owner, string title, string text, string ok, bool danger) { return Choose(owner, title, text, danger, "取消", ok) == 1; }
        public static void Info(IWin32Window owner, string title, string text) { Choose(owner, title, text, false, "知道了"); }
    }

    /// <summary>概况页和结果页用的滚动容器：自己画内容，按钮是真正的控件（可以用键盘）。</summary>
    abstract class Canvas : Panel
    {
        readonly List<Btn> btns = new List<Btn>();
        int used;

        protected Canvas()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;
            AutoScroll = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
            HandleCreated += delegate { Theme.DarkScroll(this); };
        }

        protected static int S(int v) { return Theme.S(v); }
        protected const TextFormatFlags Fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;

        /// <summary>内容或大小变了之后重新摆放按钮并重画。</summary>
        public void Rebuild()
        {
            if (Width < 50) return;
            SuspendLayout();
            used = 0;
            int h = Arrange(null);
            for (int i = used; i < btns.Count; i++) btns[i].Visible = false;
            AutoScrollMinSize = new Size(0, h);
            ResumeLayout();
            Invalidate();
        }

        /// <summary>g 为 null 时只摆放按钮；否则绘制。返回内容高度。两次走同一套坐标，不会错位。</summary>
        protected abstract int Arrange(Graphics g);

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (IsHandleCreated) Rebuild(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible && IsHandleCreated) Rebuild(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            Arrange(e.Graphics);
        }

        /// <summary>右对齐放一个小按钮，返回它占的宽度。</summary>
        protected int Button(Graphics g, string text, int kind, int right, int midY, Action click)
        {
            int w = TextRenderer.MeasureText(text, Theme.Ui, Size.Empty, TextFormatFlags.NoPadding).Width + S(28);
            if (g != null) return w;
            Btn b;
            if (used < btns.Count) b = btns[used];
            else
            {
                b = new Btn("", null, 0) { Small = true };
                b.Click += delegate(object o, EventArgs e) { var a = ((Btn)o).Tag as Action; if (a != null) a(); };
                btns.Add(b);
                Controls.Add(b);
            }
            b.TabIndex = used++;
            b.Text = text;
            b.AccessibleName = text;
            b.Kind = kind;
            b.Tag = click;
            b.SetBounds(right - w, midY - S(14) + AutoScrollPosition.Y, w, S(28));
            b.Visible = true;
            b.Invalidate();
            return w;
        }

        protected static void Txt(Graphics g, string t, Font f, Color c, int x, int y, int w, int h) { if (g != null && w > 0) TextRenderer.DrawText(g, t, f, new Rectangle(x + (int)g.Transform.OffsetX, y + (int)g.Transform.OffsetY, w, h), c, Fl); }
        protected static void TxtR(Graphics g, string t, Font f, Color c, int right, int y, int w, int h) { if (g != null && w > 0) TextRenderer.DrawText(g, t, f, new Rectangle(right - w + (int)g.Transform.OffsetX, y + (int)g.Transform.OffsetY, w, h), c, Fl | TextFormatFlags.Right); }
        protected static void Line(Graphics g, int x, int y, int w) { if (g != null) using (var p = new Pen(Theme.Border)) g.DrawLine(p, x, y, x + w, y); }
        protected static int Measure(string t, Font f) { return TextRenderer.MeasureText(t, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width; }
    }
}
