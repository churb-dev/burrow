using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;

namespace Burrow
{
    static class Theme
    {
        public static readonly Color Back = Color.FromArgb(0x17, 0x19, 0x1C), Panel = Color.FromArgb(0x1F, 0x22, 0x26), Hover = Color.FromArgb(0x2A, 0x2E, 0x34),
            Line = Color.FromArgb(0x33, 0x38, 0x3F), Text = Color.FromArgb(0xEC, 0xEE, 0xF0), Muted = Color.FromArgb(0xA3, 0xA9, 0xB1), Faint = Color.FromArgb(0x80, 0x87, 0x90),
            Accent = Color.FromArgb(0x33, 0x8C, 0xED), AccentDeep = Color.FromArgb(0x1B, 0x64, 0xBE);

        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static Icon AppIcon { get { return Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } }

        public static string Size(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double n = bytes;
            int u = 0;
            while (n >= 1000 && u < 4) { n /= 1024; u++; }
            return n.ToString(u > 2 && n < 100 ? "0.#" : "0") + " " + units[u];
        }

        public static string Hours(double seconds)
        {
            int minutes = (int)Math.Round(seconds / 60);
            if (minutes < 60) return minutes + "m";
            if (minutes >= 6000 || minutes % 60 == 0) return (minutes / 60).ToString("#,0") + "h";
            return minutes / 60 + "h " + minutes % 60 + "m";
        }

        public static string Ago(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "Never";
            TimeSpan t = DateTime.UtcNow - utc;
            if (t.TotalMinutes < 1) return "Just now";
            if (t.TotalMinutes < 60) return (int)t.TotalMinutes + " min ago";
            if (t.TotalHours < 24) return (int)t.TotalHours + (t.TotalHours < 2 ? " hour ago" : " hours ago");
            DateTime local = utc.ToLocalTime();
            if (local.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
            return local.ToString(local.Year == DateTime.Now.Year ? "d MMM" : "d MMM yyyy");
        }
    }

    /// <summary>A window that draws itself. Each redraw also lists what can be clicked, so nothing runs while it sits idle.</summary>
    abstract class Surface : Form
    {
        class Spot { public Rectangle Area; public Action Click; public Action<Point> Menu; public string Tip; }

        readonly List<Spot> spots = new List<Spot>();
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        readonly ToolTip tips = new ToolTip { InitialDelay = 350, ReshowDelay = 100 };
        Spot hot;
        Rectangle clip = Rectangle.Empty, scrollArea, scrollBar;
        int scrollDrag = -1;
        protected float S = 1;
        protected int Offset, ScrollMax;
        protected Point Mouse = new Point(-1, -1);

        protected Surface()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            KeyPreview = true;
            Icon = Theme.AppIcon;
        }

        protected abstract void Draw(Graphics g, int w, int h);

        /// <summary>Scales a size for the screen this window is on.</summary>
        protected int P(double n) { return (int)Math.Round(n * S); }
        protected Rectangle R(int x, int y, int w, int h) { return new Rectangle(x, y, Math.Max(0, w), Math.Max(0, h)); }

        protected Font F(double size, bool bold = false, string family = "Segoe UI")
        {
            string key = size + "|" + bold + "|" + family;
            Font f;
            if (!fonts.TryGetValue(key, out f)) fonts[key] = f = new Font(family, (float)(size * S), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
        }

        /// <summary>The display face, used for names and numbers.</summary>
        protected Font D(double size) { return F(size, false, "Bahnschrift"); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Rescale(Native.GetDpiForWindow(Handle) / 96f);
            int dark = 1, caption = ColorTranslator.ToWin32(Theme.Back);
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            Native.DwmSetWindowAttribute(Handle, 35, ref caption, 4);
        }

        void Rescale(float scale)
        {
            if (scale <= 0) scale = 1;
            S = scale;
            foreach (Font f in fonts.Values) f.Dispose();
            fonts.Clear();
            OnScaled();
            Invalidate();
        }

        protected virtual void OnScaled() { }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_DPICHANGED)
            {
                var r = (Native.RECT)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                Rescale(((int)m.WParam.ToInt64() & 0xFFFF) / 96f);
                SetBounds(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            spots.Clear();
            clip = scrollArea = Rectangle.Empty;
            Draw(g, ClientSize.Width, ClientSize.Height);
            hot = Find(Mouse);
        }

        // ---- drawing ----

        protected void Say(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags extra = TextFormatFlags.Default)
        {
            if (r.Width <= 0 || r.Height <= 0 || string.IsNullOrEmpty(s)) return;
            TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | extra;
            if ((extra & TextFormatFlags.WordBreak) == 0) flags |= TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, s, f, r, c, flags);
        }

        protected int Wide(Graphics g, string s, Font f) { return TextRenderer.MeasureText(g, s, f, new Size(9999, 999), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width; }

        protected void Fill(Graphics g, Color c, Rectangle r, int radius = 0)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var b = new SolidBrush(c))
                if (radius <= 0) g.FillRectangle(b, r);
                else using (GraphicsPath p = Round(r, radius)) g.FillPath(b, p);
        }

        protected static GraphicsPath Round(Rectangle r, int radius)
        {
            int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected bool Over(Rectangle r) { return r.Contains(Mouse) && (clip.IsEmpty || clip.Contains(Mouse)); }

        protected void Spotted(Rectangle r, Action click, string tip = null, Action<Point> menu = null)
        {
            if (!clip.IsEmpty) r.Intersect(clip);
            if (r.Width > 0 && r.Height > 0) spots.Add(new Spot { Area = r, Click = click, Tip = tip, Menu = menu });
        }

        /// <summary>A small icon from the font that comes with Windows 10 and 11.</summary>
        protected void IconButton(Graphics g, string glyph, Rectangle r, string tip, Action click, bool on = false)
        {
            if (Over(r)) Fill(g, Theme.Line, r, P(5));
            Say(g, glyph, F(14, false, "Segoe MDL2 Assets"), on ? Theme.Accent : Over(r) ? Theme.Text : Theme.Muted, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Spotted(r, click, tip);
        }

        /// <summary>Returns the button's right edge.</summary>
        protected int Press(Graphics g, string text, int x, int y, Action click, bool primary = false, string tip = null)
        {
            Font f = F(13, primary);
            Rectangle r = R(x, y, Wide(g, text, f) + P(28), P(32));
            Color back = primary ? (Over(r) ? Theme.Mix(Theme.AccentDeep, Theme.Accent, .5) : Theme.AccentDeep) : Over(r) ? Theme.Line : Theme.Hover;
            Fill(g, back, r, P(6));
            Say(g, text, f, primary ? Color.White : Theme.Text, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Spotted(r, click, tip);
            return r.Right;
        }

        /// <summary>Starts a scrolling area. Draw its contents offset by -Offset, then call EndScroll with their full height.</summary>
        protected void BeginScroll(Graphics g, Rectangle area) { clip = scrollArea = area; g.SetClip(area); }

        protected void EndScroll(Graphics g, int height)
        {
            g.ResetClip();
            Rectangle area = scrollArea;
            clip = Rectangle.Empty;
            ScrollMax = Math.Max(0, height - area.Height);
            if (Offset > ScrollMax) { Offset = ScrollMax; Invalidate(); }
            if (ScrollMax == 0) { scrollBar = Rectangle.Empty; return; }
            int size = Math.Max(P(28), area.Height * area.Height / height), top = area.Y + (int)((long)(area.Height - size) * Offset / ScrollMax);
            scrollBar = R(area.Right - P(8), top, P(5), size);
            Fill(g, scrollDrag >= 0 || Mouse.X > area.Right - P(14) ? Theme.Faint : Theme.Line, scrollBar, P(3));
        }

        protected void ScrollTo(int y)
        {
            y = Math.Max(0, Math.Min(ScrollMax, y));
            if (y == Offset) return;
            Offset = y;
            Invalidate();
        }

        // ---- input ----

        Spot Find(Point p)
        {
            for (int i = spots.Count - 1; i >= 0; i--) if (spots[i].Area.Contains(p)) return spots[i];
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Mouse = e.Location;
            if (scrollDrag >= 0)
            {
                ScrollTo((int)((long)(e.Y - scrollDrag - scrollArea.Y) * ScrollMax / Math.Max(1, scrollArea.Height - scrollBar.Height)));
                return;
            }
            Spot now = Find(Mouse);
            if (now == hot || (now != null && hot != null && now.Area == hot.Area)) return;
            hot = now;
            Cursor = now != null && now.Click != null ? Cursors.Hand : Cursors.Default;
            tips.SetToolTip(this, now == null ? null : now.Tip);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Mouse = new Point(-1, -1);
            hot = null;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && !scrollBar.IsEmpty && e.X >= scrollBar.X - P(6) && e.Y >= scrollBar.Y && e.Y <= scrollBar.Bottom) scrollDrag = e.Y - scrollBar.Y;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (scrollDrag >= 0) { scrollDrag = -1; Invalidate(); return; }
            Spot s = Find(e.Location);
            if (s == null) return;
            if (e.Button == MouseButtons.Left && s.Click != null) { s.Click(); if (!IsDisposed) Invalidate(); }
            else if (e.Button == MouseButtons.Right && s.Menu != null) s.Menu(e.Location);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollTo(Offset - e.Delta * P(72) / 120);
        }

        protected void ShowMenu(Point at, params ToolStripItem[] items)
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false, Renderer = new DarkMenu(), BackColor = Theme.Panel, ForeColor = Theme.Text, Font = new Font("Segoe UI", 9f) };
            menu.Items.AddRange(items);
            menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
            menu.Show(this, at);
        }

        protected static ToolStripItem Item(string text, Action click)
        {
            return new ToolStripMenuItem(text, null, (s, e) => click()) { ForeColor = Theme.Text };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (Font f in fonts.Values) f.Dispose();
                fonts.Clear();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    class DarkMenu : ToolStripProfessionalRenderer
    {
        class Colors : ProfessionalColorTable
        {
            public override Color MenuItemSelected { get { return Theme.Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Theme.Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Theme.Hover; } }
            public override Color MenuItemBorder { get { return Theme.Hover; } }
            public override Color MenuBorder { get { return Theme.Line; } }
            public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
            public override Color SeparatorDark { get { return Theme.Line; } }
            public override Color SeparatorLight { get { return Theme.Panel; } }
        }
        public DarkMenu() : base(new Colors()) { RoundedEdges = false; }
    }

    /// <summary>A panel that slides in at the side of the screen, over whatever is open.</summary>
    abstract class Overlay : Surface
    {
        readonly int wide, tall;
        readonly Timer slide = new Timer { Interval = 10 };
        int step;
        Rectangle home;
        const int Steps = 8;

        protected Overlay(string title, int wide, int tall)
        {
            this.wide = wide;
            this.tall = tall;
            Text = title;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Opacity = 0;
            slide.Tick += (s, e) => Slide();
        }

        /// <summary>False leaves the keyboard with the game or app underneath.</summary>
        protected abstract bool TakesFocus { get; }
        protected override bool ShowWithoutActivation { get { return !TakesFocus; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x80 | 0x8; // tool window, topmost
                if (!TakesFocus) p.ExStyle |= 0x08000000; // no activate
                return p;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;
            Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        }

        /// <summary>Opens on the screen the mouse is on.</summary>
        public void Open()
        {
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(area.Right - 50, area.Top + 20); // First, so Windows reports that screen's scaling.
            IntPtr h = Handle;
            S = Native.GetDpiForWindow(h) / 96f;
            int margin = P(16), w = Math.Min(P(wide), area.Width - margin * 2), t = Math.Min(P(tall), area.Height - margin * 2);
            home = new Rectangle(area.Right - w - margin, area.Top + margin, w, t);
            step = SystemInformation.UIEffectsEnabled ? 0 : Steps;
            Bounds = home;
            Slide();
            Show();
            if (TakesFocus) { Activate(); Native.SetForegroundWindow(Handle); }
            if (step < Steps) slide.Start();
        }

        void Slide()
        {
            double left = 1 - Math.Min(1, step / (double)Steps);
            left = left * left * left;
            // Never past the screen edge, where the panel would show on the next monitor.
            Location = new Point(home.X + (int)(P(14) * left), home.Y);
            Opacity = .97 * (1 - left);
            if (step++ >= Steps) slide.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) slide.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>A small box that asks for one line of text.</summary>
    class AskForm : Form
    {
        readonly TextBox box = new TextBox();

        AskForm(string title, string question, string value)
        {
            Text = title;
            Icon = Theme.AppIcon;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(380, 132);
            var label = new Label { Text = question };
            label.SetBounds(16, 14, 348, 34);
            box.Text = value;
            box.BackColor = Theme.Hover;
            box.ForeColor = Theme.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.SetBounds(16, 52, 348, 24);
            Button ok = Flat("OK", 184, DialogResult.OK), cancel = Flat("Cancel", 278, DialogResult.Cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { label, box, ok, cancel });
        }

        Button Flat(string text, int x, DialogResult result)
        {
            var b = new Button { Text = text, DialogResult = result, FlatStyle = FlatStyle.Flat, BackColor = result == DialogResult.OK ? Theme.AccentDeep : Theme.Hover };
            b.FlatAppearance.BorderSize = 0;
            b.SetBounds(x, 90, 86, 28);
            return b;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        }

        /// <summary>Returns the answer, or null if cancelled.</summary>
        public static string Ask(IWin32Window owner, string title, string question, string value)
        {
            using (var f = new AskForm(title, question, value)) return f.ShowDialog(owner) == DialogResult.OK ? f.box.Text.Trim() : null;
        }
    }
}
