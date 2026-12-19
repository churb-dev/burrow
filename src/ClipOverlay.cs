using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Burrow
{
    /// <summary>The list of things copied before. Click one and it's on the clipboard again.</summary>
    class ClipOverlay : Overlay
    {
        readonly Vault vault;
        readonly Action<bool> pause;
        readonly IntPtr before;
        readonly TextBox search = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Hover, ForeColor = Theme.Text };
        readonly Dictionary<string, Image> thumbs = new Dictionary<string, Image>();
        readonly Timer leave = new Timer { Interval = 260 };
        List<Clip> shown;
        int selected;
        bool clearing, closing, follow;
        string copied;

        public ClipOverlay(Vault vault, Action<bool> pause) : base("Burrow Clipboard" + Store.Tag, 420, 660)
        {
            this.vault = vault;
            this.pause = pause;
            before = Native.GetForegroundWindow();
            search.TextChanged += (s, e) => { selected = 0; Offset = 0; Filter(); };
            leave.Tick += (s, e) => Exit(true);
            Controls.Add(search);
            vault.Changed += Filter;
            Filter();
        }

        protected override bool TakesFocus { get { return true; } }

        protected override void OnScaled() { search.Font = F(14); }

        void Filter()
        {
            string find = search.Text.Trim();
            shown = vault.Clips.Where(c => find == "" || c.Text.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0 || (c.Kind == ClipKind.Image && "image picture screenshot".Contains(find.ToLowerInvariant())))
                .OrderByDescending(c => c.Pinned).ThenByDescending(c => c.Time).ToList();
            selected = Math.Max(0, Math.Min(selected, shown.Count - 1));
            Invalidate();
        }

        // ---- drawing ----

        protected override void Draw(Graphics g, int w, int h)
        {
            int pad = P(16);
            Say(g, "Clipboard", D(20), Theme.Text, R(pad, P(14), P(160), P(28)), TextFormatFlags.VerticalCenter);
            IconButton(g, "\uE711", R(w - pad - P(28), P(14), P(28), P(28)), "Close (Esc)", () => Exit(true));
            IconButton(g, vault.Paused ? "\uE768" : "\uE769", R(w - pad - P(60), P(14), P(28), P(28)), vault.Paused ? "Start saving copies again" : "Stop saving copies for now", () => { pause(!vault.Paused); Invalidate(); }, vault.Paused);

            Rectangle box = R(pad, P(52), w - pad * 2, P(34));
            Fill(g, Theme.Hover, box, P(6));
            Say(g, "\uE721", F(13, false, "Segoe MDL2 Assets"), Theme.Muted, R(box.X + P(10), box.Y, P(16), box.Height), TextFormatFlags.VerticalCenter);
            var at = R(box.X + P(34), box.Y + (box.Height - search.PreferredHeight) / 2, box.Width - P(44), search.PreferredHeight);
            if (search.Bounds != at) search.Bounds = at;

            int top = P(96), foot = P(44);
            Rectangle area = R(0, top, w, h - top - foot);
            if (shown.Count == 0)
            {
                string empty = search.Text != "" ? "Nothing you copied matches that." : vault.Paused ? "Saving is paused. Press the play button to start again." : "Copy something and it will show up here.";
                Say(g, empty, F(13), Theme.Muted, R(pad, top + P(40), w - pad * 2, P(60)), TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
            }
            else
            {
                BeginScroll(g, area);
                int y = top - Offset;
                bool pinned = false;
                for (int i = 0; i < shown.Count; i++)
                {
                    Clip c = shown[i];
                    if ((i == 0 && c.Pinned) || (pinned && !c.Pinned))
                    {
                        Say(g, c.Pinned ? "Pinned" : "Recent", F(12), Theme.Faint, R(pad, y, P(200), P(22)), TextFormatFlags.VerticalCenter);
                        y += P(24);
                    }
                    pinned = c.Pinned;
                    int rowHeight = RowHeight(g, c, w - pad * 2 - P(24)) + P(34);
                    Rectangle row = R(pad, y, w - pad * 2 - P(4), rowHeight);
                    if (follow && i == selected)
                    {
                        follow = false;
                        if (row.Y < area.Y) ScrollTo(Offset + row.Y - area.Y); else if (row.Bottom > area.Bottom) ScrollTo(Offset + row.Bottom - area.Bottom);
                    }
                    if (row.Bottom > area.Y && row.Y < area.Bottom) Row(g, c, row, i == selected);
                    y += rowHeight + P(6);
                }
                EndScroll(g, y + Offset - top);
            }

            using (var line = new Pen(Theme.Line)) g.DrawLine(line, 0, h - foot, w, h - foot);
            string note = vault.Paused ? "Saving is paused" : vault.Skipped > 0 ? "Left out " + vault.Skipped + (vault.Skipped == 1 ? " that looks like a password" : " that look like passwords") : "Click to copy again";
            Say(g, note, F(12), Theme.Muted, R(pad, h - foot, w - pad * 2 - P(140), foot), TextFormatFlags.VerticalCenter);
            int loose = vault.Clips.Count(c => !c.Pinned);
            if (loose > 0)
            {
                string label = clearing ? "Delete " + loose + " for good?" : "Clear all";
                Rectangle r = R(w - pad - Wide(g, label, F(12)), h - foot, Wide(g, label, F(12)), foot);
                Say(g, label, F(12), Over(r) || clearing ? Theme.Text : Theme.Muted, r, TextFormatFlags.VerticalCenter);
                Spotted(r, () => { if (clearing) vault.Clear(); clearing = !clearing; }, "Pinned ones are kept");
            }
        }

        static string Preview(Clip c)
        {
            if (c.Kind == ClipKind.Files) return string.Join("\n", c.Text.Split('\n').Take(3).Select(Path.GetFileName));
            string head = c.Text.Length > 400 ? c.Text.Substring(0, 400) : c.Text;
            return Regex.Replace(head.Trim(), @"[ \t]*\r?\n([ \t]*\r?\n)*", "\n").Replace("\t", "    ");
        }

        int RowHeight(Graphics g, Clip c, int width)
        {
            if (c.Kind == ClipKind.Image) return P(92);
            int lines = Preview(c).Split('\n').Length;
            if (lines > 1) return F(13).Height * Math.Min(3, lines) + P(4);
            int full = TextRenderer.MeasureText(g, Preview(c), F(13), new Size(width, 9999), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height;
            int one = F(13).Height;
            return Math.Max(one, Math.Min(full, one * 3)) + P(4); // room for the tails of letters like g
        }

        void Row(Graphics g, Clip c, Rectangle r, bool chosen)
        {
            bool over = Over(r), done = copied == c.Id;
            Fill(g, over || done ? Theme.Hover : Theme.Panel, r, P(7));
            if (chosen || done)
                using (GraphicsPath p = Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), P(7)))
                using (var pen = new Pen(done ? Theme.Accent : Theme.Faint)) g.DrawPath(pen, p);
            Spotted(r, () => Use(c));

            Rectangle body = R(r.X + P(12), r.Y + P(9), r.Width - P(24), r.Height - P(36));
            if (c.Kind == ClipKind.Image)
            {
                Image thumb = Thumb(c, body.Width, body.Height);
                if (thumb != null) g.DrawImage(thumb, body.X, body.Y, thumb.Width, thumb.Height);
                else Say(g, "This picture can't be opened any more.", F(13), Theme.Muted, body);
            }
            else
            {
                string[] text = Preview(c).Split('\n');
                int one = F(13).Height;
                // One long line wraps. Several lines, like code or a list, each keep their own.
                if (text.Length == 1) Say(g, text[0], F(13), Theme.Text, body, TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
                else for (int i = 0; i < Math.Min(3, text.Length); i++) Say(g, text[i], F(13), Theme.Text, R(body.X, body.Y + one * i, body.Width, one + P(2)));
            }

            int lines = c.Kind == ClipKind.Files ? c.Text.Split('\n').Length : 0;
            string about = Theme.Ago(c.Time) + (c.Kind == ClipKind.Image ? "  \u00B7  " + c.Text : lines > 0 ? "  \u00B7  " + lines + (lines == 1 ? " file" : " files") : c.Text.Length > 400 ? "  \u00B7  " + c.Text.Length.ToString("#,0") + " characters" : "");
            Say(g, done ? "Copied" : about, F(11.5), done ? Theme.Text : Theme.Faint, R(r.X + P(12), r.Bottom - P(24), r.Width - P(90), P(18)), TextFormatFlags.VerticalCenter);
            if (over || chosen || c.Pinned) IconButton(g, c.Pinned ? "\uE841" : "\uE718", R(r.Right - P(58), r.Bottom - P(28), P(24), P(24)), c.Pinned ? "Unpin" : "Pin to the top and keep", () => vault.Pin(c), c.Pinned);
            if (over || chosen) IconButton(g, "\uE74D", R(r.Right - P(31), r.Bottom - P(28), P(24), P(24)), "Delete", () => vault.Delete(c));
        }

        Image Thumb(Clip c, int w, int h)
        {
            Image t;
            if (thumbs.TryGetValue(c.Id, out t)) return t;
            using (Image full = vault.LoadImage(c))
            {
                if (full != null)
                {
                    double scale = Math.Min(1, Math.Min(w / (double)full.Width, h / (double)full.Height));
                    t = new Bitmap(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
                    using (Graphics g = Graphics.FromImage(t)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, t.Width, t.Height); }
                }
            }
            return thumbs[c.Id] = t;
        }

        // ---- using it ----

        void Use(Clip c)
        {
            if (copied != null) return;
            try { vault.Copy(c); }
            catch (System.Runtime.InteropServices.ExternalException) { return; } // Another program is holding the clipboard. They can click again.
            copied = c.Id;
            Invalidate();
            leave.Start();
        }

        void Exit(bool goBack)
        {
            if (closing) return;
            closing = true;
            if (goBack && before != IntPtr.Zero) Native.SetForegroundWindow(before);
            Close();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (copied == null) Exit(false);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            Clip c = shown.Count > 0 ? shown[selected] : null;
            switch (key)
            {
                case Keys.Escape: Exit(true); return true;
                case Keys.Down: Step(1); return true;
                case Keys.Up: Step(-1); return true;
                case Keys.PageDown: Step(5); return true;
                case Keys.PageUp: Step(-5); return true;
                case Keys.Enter: if (c != null) Use(c); return true;
                case Keys.Control | Keys.P: if (c != null) vault.Pin(c); return true;
                case Keys.Delete: if (c != null && search.SelectionStart == search.TextLength && search.SelectionLength == 0) { vault.Delete(c); return true; } break;
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        void Step(int by)
        {
            selected = Math.Max(0, Math.Min(shown.Count - 1, selected + by));
            follow = true;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                vault.Changed -= Filter;
                leave.Dispose();
                foreach (Image t in thumbs.Values) if (t != null) t.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
