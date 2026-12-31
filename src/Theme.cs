using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GeekCleaner
{
    /// <summary>配色、字体与绘图辅助。</summary>
    static class Theme
    {
        public static float Scale = 1f;

        // 深色在前，浅色在后。界面代码只用这里的名字，不直接写颜色。
        public static bool Light;
        public static Color Bg, Side, Panel, PanelHi, Sel, Border, Edge, Line, Text, Sub, Accent, Accent2, Violet, Danger, Warn, OnAccent, Dim;

        static Color Rgb(int v) { return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255); }
        static Color[] Pal(bool light)
        {
            int[] v = light
                ? new[] { 0xF6F7FA, 0xECEFF4, 0xFFFFFF, 0xDFE4ED, 0xD6EEE8, 0xD9DEE8, 0xA9B2C4, 0xE6E9F0, 0x181C26, 0x535C70, 0x007A60, 0x026BB2, 0x6650DC, 0xC0203F, 0x995300, 0xFEFFFF, 0xB6BECD }
                : new[] { 0x101219, 0x0B0D13, 0x181B25, 0x212533, 0x1C2E34, 0x2C3142, 0x4E566E, 0x1A1D28, 0xE8ECF5, 0xA3ABC0, 0x3DF5C4, 0x38BDF8, 0x8B7CFF, 0xFF6B81, 0xFFBE6E, 0x05241D, 0x4A526A };
            var c = new Color[v.Length];
            for (int i = 0; i < v.Length; i++) c[i] = Rgb(v[i]);
            return c;
        }

        static void Take(Color[] c)
        {
            Bg = c[0]; Side = c[1]; Panel = c[2]; PanelHi = c[3]; Sel = c[4]; Border = c[5]; Edge = c[6]; Line = c[7]; Text = c[8]; Sub = c[9];
            Accent = c[10]; Accent2 = c[11]; Violet = c[12]; Danger = c[13]; Warn = c[14]; OnAccent = c[15]; Dim = c[16];
        }

        static Theme() { Take(Pal(false)); }

        static bool SystemLight()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v != 0;
                }
            }
            catch { return false; }
        }

        /// <summary>换主题。返回“旧颜色 → 新颜色”，没有变化时返回 null。</summary>
        public static Dictionary<int, Color> Use(string mode)
        {
            bool light = mode == "light" || mode == "auto" && SystemLight();
            if (light == Light) return null;
            Color[] from = Pal(Light), to = Pal(light);
            Light = light;
            Take(to);
            letters.Clear();
            try { SetPreferredAppMode(light ? 3 : 2); FlushMenuThemes(); } catch { }
            var d = new Dictionary<int, Color>();
            for (int i = 0; i < from.Length; i++) d[from[i].ToArgb()] = to[i];
            return d;
        }

        /// <summary>图表色块用的颜色写成文字时：浅色主题下加深，保证看得清。</summary>
        public static Color Ink(Color c) { return Light ? Mix(c, Color.Black, 0.45f) : c; }

        public static string Face { get { return L.En ? "Segoe UI" : "Microsoft YaHei UI"; } }

        public static Font Brand, Ui, UiBold, Small, Title, Head, Glyph, GlyphBig;
        public static Icon AppIcon;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string id);
        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        static extern void FlushMenuThemes();
        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        /// <summary>去掉窗口的横向滚动条样式（列始终撑满宽度，不需要横向滚动）。</summary>
        public static void NoHScroll(IntPtr hwnd)
        {
            int st = GetWindowLong(hwnd, -16);
            if ((st & 0x00100000) != 0) SetWindowLong(hwnd, -16, st & ~0x00100000);
        }

        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr hwnd, out RECT r);
        struct RECT { public int L, T, R, B; }

        /// <summary>实时的客户区宽度（WinForms 缓存的 ClientSize 在滚动条出现时不会及时更新）。</summary>
        public static int ClientWidth(Control c)
        {
            RECT r;
            return c.IsHandleCreated && GetClientRect(c.Handle, out r) ? r.R - r.L : c.ClientSize.Width;
        }

        public static int ClientHeight(Control c)
        {
            RECT r;
            return c.IsHandleCreated && GetClientRect(c.Handle, out r) ? r.B - r.T : c.ClientSize.Height;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, string lp);

        public static int S(int v) { return (int)Math.Round(v * Scale); }

        public static void Init()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f * Prefs.Zoom;
            string f = Face;
            float z = Prefs.Zoom;
            Ui = new Font(f, 9f * z);
            UiBold = new Font(f, 9f * z, FontStyle.Bold);
            Small = new Font(f, 8f * z);
            Title = new Font(f, 17f * z, FontStyle.Bold);
            Head = new Font(f, 12.5f * z, FontStyle.Bold);
            Brand = new Font("Segoe UI", 11.5f * z, FontStyle.Bold);
            string gf = "Segoe Fluent Icons";
            using (var t = new Font(gf, 10f)) if (t.Name != gf) gf = "Segoe MDL2 Assets";
            Glyph = new Font(gf, 10.5f * z);
            GlyphBig = new Font(gf, 12.5f * z);
            Use(Prefs.Get("theme", "auto"));
            try { SetPreferredAppMode(Light ? 3 : 2); } catch { }
            try
            {
                using (Stream s = typeof(Theme).Assembly.GetManifestResourceStream("GeekCleaner.app.ico"))
                    if (s != null) AppIcon = new Icon(s);
            }
            catch { }
        }

        public static void DarkTitle(Form f)
        {
            try { int v = Light ? 0 : 1; DwmSetWindowAttribute(f.Handle, 20, ref v, 4); } catch { }
        }

        public static void DarkScroll(Control c)
        {
            try { SetWindowTheme(c.Handle, Light ? "Explorer" : "DarkMode_Explorer", null); } catch { }
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            float d = rad * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            var p = new GraphicsPath();
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float rad)
        {
            using (var p = Round(r, rad))
            using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void DrawRound(Graphics g, Color c, RectangleF r, float rad)
        {
            using (var p = Round(r, rad))
            using (var pen = new Pen(c, 1f)) g.DrawPath(pen, p);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        /// <summary>state: 0 未选, 1 已选, 2 部分选中</summary>
        public static void DrawCheck(Graphics g, Rectangle r, int state)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            if (state == 0) DrawRound(g, Light ? Color.FromArgb(118, 128, 150) : Color.FromArgb(126, 134, 158), rf, r.Width * 0.25f);
            else
            {
                FillRound(g, Accent, rf, r.Width * 0.25f);
                using (var pen = new Pen(OnAccent, Math.Max(1.6f, r.Width * 0.13f)))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    if (state == 1)
                        g.DrawLines(pen, new[] {
                            new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.52f),
                            new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.70f),
                            new PointF(r.X + r.Width * 0.77f, r.Y + r.Height * 0.32f) });
                    else
                        g.DrawLine(pen, r.X + r.Width * 0.28f, r.Y + r.Height * 0.5f, r.X + r.Width * 0.72f, r.Y + r.Height * 0.5f);
                }
            }
            g.SmoothingMode = old;
        }

        static readonly Dictionary<string, Bitmap> letters = new Dictionary<string, Bitmap>();
        static Color[] palette { get { return new[] { Accent, Accent2, Violet, Danger, Warn, Light ? Color.FromArgb(190, 50, 120) : Color.FromArgb(244, 114, 182) }; } }

        /// <summary>没有图标的程序：用首字母生成一个彩色占位图标。</summary>
        public static Image LetterIcon(string name)
        {
            string ch = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant();
            int ci = (ch[0] * 7 + (name ?? "").Length) % palette.Length;
            string key = ch + ci;
            Bitmap bmp;
            if (letters.TryGetValue(key, out bmp)) return bmp;
            int s = S(22);
            bmp = new Bitmap(s, s);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Color c = palette[ci];
                FillRound(g, Color.FromArgb(50, c), new RectangleF(0, 0, s, s), s * 0.28f);
                using (var b = new SolidBrush(c))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(ch, UiBold, b, new RectangleF(0, 1, s, s), sf);
            }
            letters[key] = bmp;
            return bmp;
        }
    }

    /// <summary>
    /// 程序标志：一个渐变的 “G” 环，开口处逐渐碎裂成像素方块飞散 —— 寓意把程序“分解、抹除”。
    /// 图标文件和界面里的标志共用这段矢量绘制代码。
    /// </summary>
    static class Logo
    {
        public static void Draw(Graphics g, float x, float y, float s)
        {
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            bool tiny = s < 28;

            RectangleF r = new RectangleF(x + s * 0.03f, y + s * 0.03f, s * 0.94f, s * 0.94f);
            using (GraphicsPath path = Theme.Round(r, s * 0.23f))
            {
                using (var b = new LinearGradientBrush(r, Color.FromArgb(38, 42, 84), Color.FromArgb(9, 11, 20), 60f))
                    g.FillPath(b, path);
                g.SetClip(path);
                Glow(g, x - s * 0.30f, y + s * 0.38f, s * 0.95f, Color.FromArgb(105, 61, 245, 196));
                Glow(g, x + s * 0.45f, y - s * 0.30f, s * 0.85f, Color.FromArgb(120, 139, 124, 255));
                g.ResetClip();
                using (var p = new Pen(Color.FromArgb(46, 255, 255, 255), Math.Max(1f, s * 0.008f))) g.DrawPath(p, path);
            }

            float cx = x + s * (tiny ? 0.50f : 0.455f), cy = y + s * (tiny ? 0.50f : 0.555f);
            float R = s * (tiny ? 0.265f : 0.235f), w = s * (tiny ? 0.15f : 0.108f);
            RectangleF ring = new RectangleF(cx - R, cy - R, 2 * R, 2 * R);
            RectangleF gb = RectangleF.Inflate(ring, w, w);
            using (var lb = new LinearGradientBrush(gb, Color.White, Color.White, -45f))
            {
                var cb = new ColorBlend();
                cb.Colors = new[] { Color.FromArgb(61, 245, 196), Color.FromArgb(56, 189, 248), Color.FromArgb(139, 124, 255) };
                cb.Positions = new[] { 0f, 0.55f, 1f };
                lb.InterpolationColors = cb;
                using (var pen = new Pen(lb, w))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = tiny ? LineCap.Round : LineCap.Flat;
                    g.DrawArc(pen, ring, 0, tiny ? 296 : 297);
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, cx + R, cy, cx + R * 0.10f, cy);
                }
            }

            if (!tiny)
            {
                // 碎裂飞散的像素块：位置 x,y  大小  不透明度  旋转角
                float[][] ps = {
                    new[] { 0.680f, 0.350f, 0.108f, 255f, 14f },
                    new[] { 0.790f, 0.282f, 0.082f, 250f, 28f },
                    new[] { 0.712f, 0.198f, 0.062f, 235f, -12f },
                    new[] { 0.862f, 0.196f, 0.054f, 215f, 40f },
                    new[] { 0.790f, 0.122f, 0.040f, 190f, 20f },
                    new[] { 0.896f, 0.340f, 0.038f, 190f, -25f },
                    new[] { 0.900f, 0.118f, 0.028f, 160f, 10f }
                };
                Color c0 = Color.FromArgb(130, 160, 255), c1 = Color.FromArgb(250, 120, 190);
                for (int i = 0; i < ps.Length; i++)
                {
                    if (s < 40 && i > 2) break;
                    float[] p = ps[i];
                    float sz = p[2] * s;
                    Color c = Theme.Mix(c0, c1, i / (float)(ps.Length - 1));
                    GraphicsState s2 = g.Save();
                    g.TranslateTransform(x + p[0] * s, y + p[1] * s);
                    g.RotateTransform(p[4]);
                    Theme.FillRound(g, Color.FromArgb((int)p[3], c), new RectangleF(-sz / 2, -sz / 2, sz, sz), sz * 0.24f);
                    g.Restore(s2);
                }
            }
            g.Restore(st);
        }

        static void Glow(Graphics g, float x, float y, float d, Color c)
        {
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(x, y, d, d);
                using (var pb = new PathGradientBrush(gp))
                {
                    pb.CenterColor = c;
                    pb.SurroundColors = new[] { Color.FromArgb(0, c) };
                    g.FillPath(pb, gp);
                }
            }
        }
    }

    // ======================================================================
    //  控件
    // ======================================================================

    class Flat : Control
    {
        public Flat()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Font = Theme.Ui;
            TabStop = false;
        }

        protected Color ParentBg { get { return Parent is GuideBar ? Theme.Mix(Theme.Bg, Theme.Accent2, 0.10f) : Parent != null ? Parent.BackColor : Theme.Bg; } }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        // ---- 键盘：Tab 可以停留，空格 / 回车等于点击 ----
        bool focusable;
        protected void Focusable() { focusable = true; TabStop = true; SetStyle(ControlStyles.Selectable, true); }
        protected void Ring(Graphics g, float rad) { Ring(g, rad, Theme.Accent2); }
        protected void Ring(Graphics g, float rad, Color c)
        {
            if (!focusable || !Focused || !KeyNavFilter.On) return;
            using (var p = Theme.Round(new RectangleF(2, 2, Width - 5, Height - 5), rad - 1))
            using (var pen = new Pen(c, 2f)) g.DrawPath(pen, p);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (focusable) Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); if (focusable) Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (focusable && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) { e.Handled = true; e.SuppressKeyPress = true; OnClick(EventArgs.Empty); }
        }
    }

    /// <summary>圆角按钮。Kind: 0 普通, 1 主要(强调色), 2 危险, 3 仅图标</summary>
    class Btn : Flat
    {
        public Func<bool> Can;     // 除了“不忙”，还要满足的条件（例如已选中程序）
        public int Kind;
        public string Glyph;
        public bool Small;
        bool hot, down;

        public Btn(string text, string glyph, int kind)
        {
            Text = text;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = text;
            Glyph = glyph;
            Kind = kind;
            Cursor = Cursors.Hand;
            Focusable();
            int w = Theme.S(15) * 2;
            Font tf = kind == 1 ? Theme.UiBold : Theme.Ui;
            if (text.Length > 0) w += TextRenderer.MeasureText(text, tf, Size.Empty, TextFormatFlags.NoPadding).Width;
            if (glyph != null) w += Theme.S(18) + (text.Length > 0 ? Theme.S(5) : 0);
            Size = new Size(text.Length == 0 ? Theme.S(34) : w, Theme.S(34));
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        /// <summary>换文字并按新文字调整宽度。</summary>
        public void Say(string text)
        {
            if (Text == text) return;
            Text = text;
            AccessibleName = text;
            int w = Theme.S(30) + TextRenderer.MeasureText(text, Kind == 1 ? Theme.UiBold : Theme.Ui, Size.Empty, TextFormatFlags.NoPadding).Width + (Glyph != null ? Theme.S(23) : 0);
            Width = w;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(ParentBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            float rad = Theme.S(8);
            Color fg;
            if (Kind == 1)
            {
                Color bg = down ? Theme.Mix(Theme.Accent, Color.Black, 0.18f) : hot ? Theme.Mix(Theme.Accent, Color.White, Theme.Light ? 0.14f : 0.25f) : Theme.Accent;
                if (!Enabled) bg = Theme.Mix(Theme.Accent, Theme.Bg, 0.75f);
                Theme.FillRound(g, bg, r, rad);
                fg = Enabled ? Theme.OnAccent : Theme.Sub;
            }
            else if (Kind == 2)
            {
                if (hot) Theme.FillRound(g, Color.FromArgb(down ? 70 : 40, Theme.Danger), r, rad);
                Theme.DrawRound(g, Color.FromArgb(Enabled ? 190 : 70, Theme.Danger), r, rad);
                fg = Enabled ? Theme.Danger : Theme.Mix(Theme.Danger, Theme.Bg, 0.6f);
            }
            else
            {
                if (Kind == 0 || hot) Theme.FillRound(g, down ? Theme.Border : hot ? Theme.PanelHi : Theme.Panel, r, rad);
                if (Kind == 0) Theme.DrawRound(g, Theme.Edge, r, rad);
                fg = Enabled ? Theme.Text : Theme.Sub;
            }
            Font tf = Kind == 1 ? Theme.UiBold : Theme.Ui;
            const TextFormatFlags fl = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            Ring(g, rad, Kind == 1 ? Theme.OnAccent : Theme.Accent2);     // 绿底上用深色才看得清
            int tw = Text.Length == 0 ? 0 : TextRenderer.MeasureText(g, Text, tf, Size.Empty, fl).Width;
            int x = Math.Max(Theme.S(6), (Width - tw - (Glyph == null ? 0 : Theme.S(18) + (tw > 0 ? Theme.S(5) : 0))) / 2);
            if (Glyph != null)
            {
                TextRenderer.DrawText(g, Glyph, Theme.Glyph, new Rectangle(x, 1, Theme.S(18), Height), fg, fl | TextFormatFlags.HorizontalCenter);
                x += Theme.S(18) + Theme.S(5);
            }
            if (Text.Length > 0)
                TextRenderer.DrawText(g, Text, tf, new Rectangle(x, 0, Width - x, Height - 1), fg, fl);
        }
    }

    /// <summary>可切换的胶囊标签（筛选、磁盘选择）。</summary>
    class Chip : Flat
    {
        bool chk, hot;
        public event EventHandler Changed;
        public bool Radio; // 单选组：点击已选中的不会取消

        public Chip(string text)
        {
            Text = text;
            AccessibleName = text;
            Cursor = Cursors.Hand;
            Focusable();
            Fit();
        }

        void Fit() { Size = new Size(TextRenderer.MeasureText(Text, Theme.Ui, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(28), Theme.S(28)); }
        public void Say(string t) { if (Text == t) return; Text = t; AccessibleName = t; Fit(); Invalidate(); }

        public bool Checked
        {
            get { return chk; }
            set { chk = value; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            if (Radio && chk) return;
            chk = !chk;
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(ParentBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            if (chk) Theme.FillRound(g, Color.FromArgb(38, Theme.Accent), r, Height / 2f);
            else if (hot) Theme.FillRound(g, Theme.Panel, r, Height / 2f);
            Theme.DrawRound(g, chk ? Color.FromArgb(170, Theme.Accent) : Theme.Edge, r, Height / 2f);
            Ring(g, Height / 2f);
            TextRenderer.DrawText(g, Text, Theme.Ui, new Rectangle(0, 0, Width, Height - 1), chk ? Theme.Accent : Theme.Sub,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    class SearchBox : Flat
    {
        public readonly TextBox Box = new TextBox();
        public DarkList List;     // 按向下或回车进入的结果列表

        public SearchBox(string cue)
        {
            Size = new Size(Theme.S(250), Theme.S(34));
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = Theme.Panel;
            Box.ForeColor = Theme.Text;
            Box.Font = Theme.Ui;
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Box.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Down && e.KeyCode != Keys.Enter) return;
                e.Handled = e.SuppressKeyPress = true;
                if (List == null || !List.Pick(0)) return;
                KeyNavFilter.On = true;
                List.Focus();
            };
            // 系统自带的占位文字太暗，自己画一个
            var hint = new Label { Text = cue, Font = Theme.Ui, ForeColor = Theme.Sub, BackColor = Theme.Panel, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.IBeam, UseMnemonic = false };
            hint.Click += delegate { Box.Focus(); };
            Box.AccessibleName = cue;
            Box.TextChanged += delegate { hint.Visible = Box.TextLength == 0; Invalidate(); };
            Box.Controls.Add(hint);
            Controls.Add(Box);
            Cursor = Cursors.IBeam;
        }

        /// <summary>右边的 ×：清除搜索内容。</summary>
        protected override void OnMouseDown(MouseEventArgs e) { if (Box.TextLength > 0 && e.X > Width - Theme.S(30)) Box.Text = ""; base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { Cursor = Box.TextLength > 0 && e.X > Width - Theme.S(30) ? Cursors.Hand : Cursors.IBeam; base.OnMouseMove(e); }
        protected override void OnClick(EventArgs e) { Box.Focus(); base.OnClick(e); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Box.SetBounds(Theme.S(36), (Height - Box.Height) / 2, Width - Theme.S(68), Box.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(ParentBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRound(g, Theme.Panel, r, Theme.S(8));
            Theme.DrawRound(g, Box.Focused ? Color.FromArgb(170, Theme.Accent) : Theme.Edge, r, Theme.S(8));
            TextRenderer.DrawText(g, "", Theme.Glyph, new Rectangle(Theme.S(10), 1, Theme.S(22), Height), Theme.Sub,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            if (Box.TextLength > 0) TextRenderer.DrawText(g, "×", Theme.Head, new Rectangle(Width - Theme.S(30), 0, Theme.S(26), Height - 2), Theme.Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>忙碌时在状态栏顶部流动的细线。</summary>
    class BusyBar : Flat
    {
        readonly Timer timer = new Timer();
        float pos;
        bool active;

        public BusyBar()
        {
            Height = Theme.S(2);
            timer.Interval = 25;
            timer.Tick += delegate { pos += 0.014f; if (pos > 1.3f) pos = -0.3f; Invalidate(); };
        }

        public bool Active
        {
            get { return active; }
            set { active = value; pos = -0.3f; timer.Enabled = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
            if (!active) return;
            int w = (int)(Width * 0.3f), x = (int)(Width * pos);
            Rectangle r = new Rectangle(x, 0, Math.Max(1, w), Height);
            using (var b = new LinearGradientBrush(r, Theme.Accent2, Theme.Accent, 0f)) e.Graphics.FillRectangle(b, r);
        }
    }

    /// <summary>左侧导航栏。最后两项（恢复区、设置）固定在底部。上下键切换。</summary>
    class Sidebar : Flat
    {
        public string[] Items = new string[0], Glyphs = new string[0];
        public event EventHandler SelectedChanged;
        int sel, hot = -1;

        public Sidebar()
        {
            BackColor = Theme.Side;
            Width = Theme.S(186);
            AccessibleRole = AccessibleRole.PageTabList;
            Focusable();
        }

        public int Selected { get { return sel; } set { sel = value; AccessibleName = Items[sel]; Invalidate(); } }

        Rectangle ItemRect(int i)
        {
            int h = Theme.S(40), foot = Items.Length - 2, y = i >= foot ? Height - Theme.S(18) - h - (Items.Length - 1 - i) * Theme.S(43) : Theme.S(84) + i * Theme.S(43);
            return new Rectangle(Theme.S(12), y, Width - Theme.S(24), h);
        }

        int Hit(Point p)
        {
            for (int i = 0; i < Items.Length; i++) if (ItemRect(i).Contains(p)) return i;
            return -1;
        }

        void Go(int i)
        {
            if (i < 0 || i >= Items.Length || i == sel) return;
            Selected = i;
            if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Go(Hit(e.Location)); base.OnMouseDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) Go(sel - 1); else if (e.KeyCode == Keys.Down) Go(sel + 1); else base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Side);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const TextFormatFlags fl = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            Logo.Draw(g, Theme.S(18), Theme.S(22), Theme.S(34));
            TextRenderer.DrawText(g, "GeekCleaner", Theme.Brand, new Rectangle(Theme.S(62), Theme.S(22), Width, Theme.S(34)), Theme.Text, fl);
            for (int i = 0; i < Items.Length; i++)
            {
                Rectangle r = ItemRect(i);
                bool s = i == sel;
                if (s || i == hot) Theme.FillRound(g, s ? Theme.PanelHi : Theme.Panel, r, Theme.S(8));
                if (s && Focused && KeyNavFilter.On) using (var p = Theme.Round(new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), Theme.S(7))) using (var pen = new Pen(Theme.Accent2, 2f)) g.DrawPath(pen, p);
                TextRenderer.DrawText(g, Glyphs[i], Theme.GlyphBig, new Rectangle(r.X + Theme.S(10), r.Y + 1, Theme.S(24), r.Height), s ? Theme.Accent : Theme.Sub, fl | TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(g, Items[i], s ? Theme.UiBold : Theme.Ui, new Rectangle(r.X + Theme.S(43), r.Y, r.Width, r.Height - 1), s ? Theme.Text : Theme.Sub, fl);
            }
        }
    }

    class DarkColors : ProfessionalColorTable
    {
        public override Color MenuItemSelected { get { return Theme.PanelHi; } }
        public override Color MenuItemBorder { get { return Theme.PanelHi; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.Border; } }
    }

    /// <summary>深色自绘列表：支持图标、复选框、彩色标签列、悬停高亮、自动撑满的列。</summary>
    class DarkList : ListView
    {
        public Func<ListViewItem, bool> CheckGetter;
        public Action<ListViewItem> CheckToggle;
        public Func<ListViewItem, Image> IconGetter;
        public Func<ListViewItem, int, Color> PillColor;
        public bool PillInk;                              // 标签用的是图表颜色，浅色主题下文字要加深
        public Func<ListViewItem, int, float> BarGetter;  // 0–1：在这一列画一根比例条；负数表示不画
        public Func<ListViewItem, int> HeaderCheck;       // 分组标题前的复选框：0 未选, 1 全选, 2 部分；null 或 -1 表示没有
        public Action<ListViewItem> HeaderToggle;
        public Func<ListViewItem, string> HeaderGetter;   // 返回非 null 的行画成分组标题（整行一段文字）
        public int FillColumn = -1, SortColumn = -1;
        public bool SortAsc = true;
        public string EmptyText;
        public Func<ListViewItem, string> SubGetter;      // 第一列的第二行小字（位置、说明）
        public Func<ListViewItem, Color> SubColor;
        int hover = -1;
        bool fitting;

        public DarkList()
        {
            OwnerDraw = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Ui;
            DoubleBuffered = true;
            var il = new ImageList();
            il.ImageSize = new Size(1, Theme.S(34));
            SmallImageList = il;
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkScroll(this); }

        /// <summary>行高（两行显示时用 S(46)）。</summary>
        public void RowHeight(int h) { SmallImageList.ImageSize = new Size(1, h); }

        int Count { get { return VirtualMode ? VirtualListSize : Items.Count; } }

        /// <summary>改变虚拟列表的行数。必须先滚回顶部：滚动位置停在下方时直接缩短，列表会一直空白。</summary>
        public void SetCount(int n)
        {
            try
            {
                SelectedIndices.Clear();
                if (VirtualListSize > 0 && IsHandleCreated) EnsureVisible(0);
                VirtualListSize = n;
                if (n > 0 && IsHandleCreated) EnsureVisible(0);
            }
            catch { }
            hover = -1;
            Invalidate();
        }

        public void Fit()
        {
            if (FillColumn < 0 || fitting || FillColumn >= Columns.Count) return;
            fitting = true;
            int w = Theme.ClientWidth(this); // 不含纵向滚动条；滚动条出现/消失时会重新计算
            lastCw = w;
            for (int i = 0; i < Columns.Count; i++) if (i != FillColumn) w -= Columns[i].Width;
            Columns[FillColumn].Width = Math.Max(Theme.S(180), w);
            if (IsHandleCreated && Height > 0 && Theme.ClientHeight(this) < Height - 4) UpdateStyles();     // 横向滚动条已经去掉，但它占的位置还空着：让系统重新计算边框
            fitting = false;
        }

        bool fixedH;
        int lastCw = -1, keepTop = -1;
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Fit();
            if (keepTop < 0) return;
            int t = keepTop;
            keepTop = -1;
            try { if (Count > 0) { EnsureVisible(Count - 1); EnsureVisible(Math.Min(t, Count - 1)); } } catch { }
            Invalidate();
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct WinPos { public IntPtr Wnd, After; public int X, Y, W, H; public uint Flags; }

        /// <summary>虚拟列表滚到下方时直接变高，会一直空白。所以变高之前先滚回顶部，变完再回到原来的位置。</summary>
        void KeepScroll(ref Message m)
        {
            if (m.Msg == 0x46 && IsHandleCreated && Count > 0)
            {
                var p = (WinPos)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(WinPos));
                if ((p.Flags & 1) == 0 && p.H > Height)
                    try { var top = TopItem; if (top != null && top.Index > 0) { keepTop = top.Index; EnsureVisible(0); } } catch { }
            }
        }
        /// <summary>重新显示时再画一次，空列表不会露出系统画的列分隔线。</summary>
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && IsHandleCreated) BeginInvoke((Action)Invalidate);
        }
        protected override void OnClientSizeChanged(EventArgs e) { base.OnClientSizeChanged(e); Fit(); }
        protected override void OnColumnWidthChanged(ColumnWidthChangedEventArgs e) { base.OnColumnWidthChanged(e); Fit(); }

        /// <summary>选中第 i 行（遇到分组标题就往下找），键盘位置和 Shift 多选的起点也放在这一行。</summary>
        public bool Pick(int i)
        {
            while (i < Count && HeaderGetter != null && HeaderGetter(Items[i]) != null) i++;
            if (i < 0 || i >= Count) return false;
            SelectedIndices.Clear();
            SelectedIndices.Add(i);
            SetAnchor(i);
            EnsureVisible(i);
            return true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        /// <summary>把键盘位置放到第 i 行，不改变选择。</summary>
        public void SetAnchor(int i)
        {
            Items[i].Focused = true;
            SendMessage(Handle, 0x1043, IntPtr.Zero, (IntPtr)i);     // LVM_SETSELECTIONMARK
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            try { if (KeyNavFilter.On && Count > 0 && FocusedItem == null) Items[0].Focused = true; } catch { }
            Invalidate();
        }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        void InvalidateRow(int i)
        {
            try { if (i >= 0 && i < Count) Invalidate(GetItemRect(i)); } catch { }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            ListViewItem it = GetItemAt(Theme.S(8), e.Y);
            int idx = it == null ? -1 : it.Index;
            if (idx != hover) { InvalidateRow(hover); hover = idx; InvalidateRow(hover); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); InvalidateRow(hover); hover = -1; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (CheckToggle == null || e.Button != MouseButtons.Left || e.X > Theme.S(36)) return;
            ListViewItem it = GetItemAt(Theme.S(8), e.Y);
            if (it == null) return;
            if (HeaderGetter == null || HeaderGetter(it) == null) { CheckToggle(it); InvalidateRow(it.Index); }
            else if (HeaderToggle != null) { HeaderToggle(it); Invalidate(); }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if ((e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) && Count > 0 && SelectedIndices.Count == 0)
            {
                // 还没选中时，第一下先选中当前行，而不是跳到下一行
                Pick(FocusedItem == null ? 0 : FocusedItem.Index);
                e.Handled = true;
                return;
            }
            if (e.KeyCode != Keys.Space || CheckToggle == null) return;
            if (HeaderToggle != null && SelectedIndices.Count == 1 && HeaderGetter(Items[SelectedIndices[0]]) != null) { HeaderToggle(Items[SelectedIndices[0]]); Invalidate(); e.Handled = true; return; }
            // 多选时统一设为同一状态（以第一行的相反状态为准）
            bool first = true, target = true;
            foreach (int i in SelectedIndices)
            {
                ListViewItem it = Items[i];
                if (HeaderGetter != null && HeaderGetter(it) != null) continue;
                if (first) { target = !CheckGetter(it); first = false; }
                if (CheckGetter(it) != target) CheckToggle(it);
                InvalidateRow(i);
            }
            e.Handled = true;
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            Graphics g = e.Graphics;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.Border)) g.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            string t = e.Header.Text + (e.ColumnIndex == SortColumn ? (SortAsc ? "  ▲" : "  ▼") : "");
            Rectangle r = Rectangle.Inflate(e.Bounds, -Theme.S(10), 0);
            TextFormatFlags fl = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            if (e.Header.TextAlign == HorizontalAlignment.Right) fl |= TextFormatFlags.Right;
            TextRenderer.DrawText(g, t, Theme.Small, r, Theme.Sub, fl);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            string hdr = HeaderGetter != null ? HeaderGetter(e.Item) : null;
            if (hdr != null)
            {
                if (e.ColumnIndex != 0) return;
                Rectangle hr = e.Item.Bounds;
                using (var b = new SolidBrush(e.Item.Selected ? Theme.Sel : Theme.Bg)) g.FillRectangle(b, hr);
                using (var p = new Pen(Theme.Border)) g.DrawLine(p, hr.Left, hr.Bottom - 1, hr.Right, hr.Bottom - 1);
                int hx = hr.X + Theme.S(10), hc = HeaderCheck == null ? -1 : HeaderCheck(e.Item);
                if (hc >= 0) { int cs = Theme.S(16); Theme.DrawCheck(g, new Rectangle(hx, hr.Y + Theme.S(3) + (hr.Height - cs) / 2, cs, cs), hc); hx += cs + Theme.S(10); }
                TextRenderer.DrawText(g, hdr, Theme.UiBold, new Rectangle(hx, hr.Y + Theme.S(6), hr.Right - hx - Theme.S(10), hr.Height - Theme.S(6)),
                    Theme.Accent2, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                return;
            }
            if (e.ColumnIndex == 0) r.Width = Columns[0].Width;
            bool sel = e.Item.Selected, hot = e.ItemIndex == hover;
            using (var b = new SolidBrush(sel ? Theme.Sel : hot ? Theme.Panel : Theme.Bg)) g.FillRectangle(b, r);
            using (var p = new Pen(Theme.Line)) g.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);

            if (Focused && KeyNavFilter.On && (e.ItemState & ListViewItemStates.Focused) != 0)
                using (var b = new SolidBrush(Theme.Accent2))
                {
                    g.FillRectangle(b, r.X, r.Y, r.Width, 2);
                    g.FillRectangle(b, r.X, r.Bottom - 3, r.Width, 2);
                    if (e.ColumnIndex == 0) g.FillRectangle(b, r.X, r.Y, 2, r.Height - 1);
                    if (e.ColumnIndex == Columns.Count - 1) g.FillRectangle(b, r.Right - 2, r.Y, 2, r.Height - 1);
                }

            int x = r.X + Theme.S(10);
            if (e.ColumnIndex == 0)
            {
                if (sel) using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.X, r.Y + Theme.S(7), Theme.S(3), r.Height - Theme.S(14));
                if (CheckGetter != null)
                {
                    int cs = Theme.S(16);
                    Theme.DrawCheck(g, new Rectangle(x, r.Y + (r.Height - cs) / 2, cs, cs), CheckGetter(e.Item) ? 1 : 0);
                    x += cs + Theme.S(10);
                }
                if (IconGetter != null)
                {
                    Image img = IconGetter(e.Item);
                    int s = Theme.S(22);
                    if (img != null)
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(img, new Rectangle(x, r.Y + (r.Height - s) / 2, s, s));
                    }
                    x += s + Theme.S(10);
                }
            }
            Rectangle tr = new Rectangle(x, r.Y, r.Right - x - Theme.S(8), r.Height - 1);
            if (tr.Width <= 0) return;
            string text = e.SubItem.Text;
            string second = e.ColumnIndex == 0 && SubGetter != null ? SubGetter(e.Item) : null;
            if (!string.IsNullOrEmpty(second))
            {
                const TextFormatFlags f2 = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                int mid = r.Y + r.Height / 2;
                TextRenderer.DrawText(g, text, Theme.Ui, new Rectangle(tr.X, mid - Theme.S(18), tr.Width, Theme.S(19)), Theme.Text, f2 | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, second, Theme.Small, new Rectangle(tr.X, mid + Theme.S(2), tr.Width, Theme.S(17)), SubColor != null ? SubColor(e.Item) : Theme.Sub, f2 | (second.IndexOf('\\') >= 0 ? TextFormatFlags.PathEllipsis : TextFormatFlags.EndEllipsis));
                return;
            }
            Color pill = PillColor != null ? PillColor(e.Item, e.ColumnIndex) : Color.Empty;
            if (!pill.IsEmpty && text.Length > 0)
            {
                int tw = TextRenderer.MeasureText(g, text, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(16);
                tw = Math.Min(tw, tr.Width);
                int ph = Theme.S(20);
                RectangleF pr = new RectangleF(x, r.Y + (r.Height - ph) / 2f, tw, ph);
                var old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRound(g, Color.FromArgb(36, pill), pr, ph / 2f);
                g.SmoothingMode = old;
                TextRenderer.DrawText(g, text, Theme.Small, Rectangle.Round(pr), PillInk ? Theme.Ink(pill) : pill,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                return;
            }
            float bar = BarGetter == null ? -1 : BarGetter(e.Item, e.ColumnIndex);
            if (bar >= 0)
            {
                int tw = Theme.S(44), bh = Theme.S(6);
                var track = new RectangleF(tr.X, r.Y + (r.Height - bh) / 2f, Math.Max(1, tr.Width - tw - Theme.S(8)), bh);
                var old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRound(g, Theme.PanelHi, track, bh / 2f);
                if (bar > 0) Theme.FillRound(g, Theme.Accent2, new RectangleF(track.X, track.Y, Math.Max(bh, track.Width * Math.Min(1f, bar)), bh), bh / 2f);
                g.SmoothingMode = old;
                TextRenderer.DrawText(g, text, Theme.Small, new Rectangle(tr.Right - tw, tr.Y, tw, tr.Height), Theme.Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                return;
            }
            TextFormatFlags fl = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            if (Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right) fl |= TextFormatFlags.Right;
            TextRenderer.DrawText(g, text, Theme.Ui, tr, e.ColumnIndex == 0 ? Theme.Text : Theme.Sub, fl);
        }

        protected override void WndProc(ref Message m)
        {
            KeepScroll(ref m);
            if (m.Msg == 0x7B && (int)m.LParam.ToInt64() == -1 && ContextMenuStrip != null && SelectedIndices.Count > 0)
            {
                // 用键盘打开菜单时，显示在选中行旁边
                Rectangle row = GetItemRect(SelectedIndices[0]);
                ContextMenuStrip.Show(this, new Point(Theme.S(60), Math.Max(0, Math.Min(row.Bottom, Height))));
                return;
            }
            if ((m.Msg == 0x0083 || m.Msg == 0x0085) && FillColumn >= 0) Theme.NoHScroll(m.HWnd); // 计算边框、画边框之前都去掉横向滚动条，否则右下角会留一个灰块
            base.WndProc(ref m);
            // 滚动条在布局/绘制过程中才出现时，事后再校正一次
            if ((m.Msg == 0x000F || m.Msg == 0x0005 || m.Msg == 0x0047) && IsHandleCreated)
            {
                bool shortH = FillColumn >= 0 && Height > 0 && Theme.ClientHeight(this) < Height - 4;     // 横向滚动条留下的空位；只补救一次，避免反复重画
                if (Theme.ClientWidth(this) != lastCw || shortH && !fixedH) { fixedH = shortH; BeginInvoke((Action)Fit); }
                else if (!shortH) fixedH = false;
            }
            if (m.Msg != 0x000F) return;
            // 用背景色盖住最后一行以下的区域（系统主题会在那里画列分隔线）
            int n = Count, y = Theme.S(28);
            try { if (n > 0) y = GetItemRect(n - 1).Bottom; } catch { return; }
            if (y >= ClientSize.Height) return;
            using (Graphics g = CreateGraphics())
            {
                using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, 0, y, ClientSize.Width, ClientSize.Height - y);
                if (n == 0 && !string.IsNullOrEmpty(EmptyText))
                    TextRenderer.DrawText(g, EmptyText, Theme.Ui, new Rectangle(0, y, ClientSize.Width, ClientSize.Height - y),
                        Theme.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
        }
    }
}
