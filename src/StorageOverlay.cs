using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Burrow
{
    /// <summary>What's filling the drive, as blocks sized by how much space they take. Stays open until toggled off.</summary>
    class StorageOverlay : Overlay
    {
        // Checked for colour blindness against this background. The last one is grey on purpose: nothing to clean up there.
        static readonly Color[] Colors = { C(0x338ced), C(0xe76624), C(0x00a888), C(0xd28e05), C(0xe24d8b), C(0x0aac23), C(0x9887ef), C(0x7d848d) };
        static readonly string[] Names = { "Games", "Video", "Pictures", "Audio", "Documents", "Archives", "Apps", "Windows & other" };

        readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 300 };
        readonly List<DriveInfo> drives;
        readonly List<string> gameFolders;
        DriveInfo drive;
        Scanner scan;
        Node at;
        Node over;
        long overRest;
        bool scanning;

        static Color C(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }

        public StorageOverlay() : base("Burrow Storage" + Store.Tag, 500, 760)
        {
            drives = DriveInfo.GetDrives().Where(d => (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady).ToList();
            gameFolders = Library.Discover().Where(g => g.Folder != null).Select(g => g.Folder).ToList();
            refresh.Tick += (s, e) => Invalidate();
            string system = Path.GetPathRoot(Environment.SystemDirectory);
            Pick(drives.FirstOrDefault(d => d.Name == system) ?? drives.First());
        }

        protected override bool TakesFocus { get { return false; } }

        void Pick(DriveInfo d)
        {
            if (scanning) scan.Stop();
            scanning = false;
            drive = d;
            scan = Scanner.Load(d.Name);
            at = scan == null ? null : scan.Root;
            // The first look scans by itself. After that it's only when asked.
            if (scan == null) Scan();
            Invalidate();
        }

        void Scan()
        {
            var now = scan = new Scanner(drive.Name, gameFolders);
            at = now.Root;
            scanning = true;
            refresh.Start();
            bool gentle = GameRunning();
            new Thread(() =>
            {
                now.Run(gentle);
                try { BeginInvoke((Action)(() => { if (scan == now) { scanning = false; refresh.Stop(); at = now.Root; Invalidate(); } })); }
                catch (InvalidOperationException) { } // Closed in the meantime.
            }) { IsBackground = true }.Start();
        }

        static bool GameRunning()
        {
            return Store.Read(Tracker.Open).Select(Session.Parse).Any(s => s != null && DateTime.UtcNow - s.End < TimeSpan.FromMinutes(6));
        }

        // ---- drawing ----

        protected override void Draw(Graphics g, int w, int h)
        {
            int pad = P(16), y = P(14);
            over = null;
            overRest = 0;
            Say(g, "Storage", D(20), Theme.Text, R(pad, y, P(120), P(28)), TextFormatFlags.VerticalCenter);
            IconButton(g, "\uE711", R(w - pad - P(28), y, P(28), P(28)), "Close", Close);
            if (!scanning) IconButton(g, "\uE72C", R(w - pad - P(60), y, P(28), P(28)), "Scan again", Scan);
            int x = pad + P(96);
            if (drives.Count > 1)
                foreach (DriveInfo d in drives)
                {
                    DriveInfo pick = d;
                    Rectangle tab = R(x, y + P(2), P(38), P(24));
                    if (d == drive || Over(tab)) Fill(g, d == drive ? Theme.Line : Theme.Hover, tab, P(5));
                    Say(g, d.Name.TrimEnd('\\'), F(13), d == drive ? Theme.Text : Theme.Muted, tab, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    if (d != drive) Spotted(tab, () => Pick(pick));
                    x += P(42);
                }

            long total, free;
            try { total = drive.TotalSize; free = drive.TotalFreeSpace; }
            catch (IOException) { Say(g, "This drive was unplugged.", F(13), Theme.Muted, R(pad, P(60), w, P(30))); return; }
            y = P(52);
            string big = Theme.Size(free) + " free";
            Say(g, big, D(26), Theme.Text, R(pad, y, w - pad * 2, P(34)), TextFormatFlags.VerticalCenter);
            Say(g, "of " + Theme.Size(total), F(13), Theme.Muted, R(pad + Wide(g, big, D(26)) + P(8), y + P(5), P(160), P(26)), TextFormatFlags.VerticalCenter);

            y = P(94);
            Bar(g, R(pad, y, w - pad * 2, P(10)), total, total - free);
            y += P(22);
            y = Legend(g, pad, y, w - pad * 2) + P(10);

            // Where you are, with a way back.
            x = pad;
            if (at.Parent != null) { IconButton(g, "\uE72B", R(x - P(4), y, P(26), P(26)), "Back", () => at = Up(at)); x += P(28); }
            string size = Theme.Size(at.Size);
            int sizeWide = Wide(g, size, F(13));
            Rectangle where = R(x, y, w - pad - x - sizeWide - P(44), P(26));
            Say(g, at.FullPath, F(13, true), Theme.Text, where, TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis);
            IconButton(g, "\uE838", R(w - pad - sizeWide - P(36), y, P(26), P(26)), "Open this folder", () => Process.Start("explorer.exe", "\"" + at.FullPath + "\""));
            Say(g, size, F(13), Theme.Muted, R(w - pad - sizeWide, y, sizeWide, P(26)), TextFormatFlags.VerticalCenter);
            y += P(32);

            int foot = P(54);
            Rectangle map = R(pad, y, w - pad * 2, h - y - foot);
            if (at.Size == 0) Say(g, scanning ? "Starting..." : "Nothing here that Burrow can see.", F(13), Theme.Muted, map, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            else Map(g, at, map, 0);
            Foot(g, R(pad, h - foot, w - pad * 2, foot));
        }

        void Bar(Graphics g, Rectangle r, long total, long used)
        {
            Fill(g, Theme.Hover, r, P(3));
            int x = r.X;
            if (!scan.Done) { Fill(g, Theme.Faint, R(x, r.Y, (int)(r.Width * (double)used / total), r.Height), P(3)); return; }
            // Files can change after a scan, so the pieces are fitted to what's used right now.
            double sum = Math.Max(1, scan.Kinds.Sum()), width = r.Width * (double)used / total;
            for (int i = 0; i < 8; i++)
            {
                int part = (int)(width * scan.Kinds[i] / sum);
                if (part > P(2)) Fill(g, Colors[i], R(x, r.Y, part - P(2), r.Height), P(2));
                x += part;
            }
        }

        int Legend(Graphics g, int left, int y, int w)
        {
            int half = (w - P(20)) / 2, row = P(22);
            for (int i = 0; i < 8; i++)
            {
                int x = left + (i / 4) * (half + P(20)), ry = y + i % 4 * row;
                Fill(g, Colors[i], R(x, ry + P(6), P(10), P(10)), P(2));
                Say(g, Names[i], F(12.5), Theme.Text, R(x + P(18), ry, half - P(80), row), TextFormatFlags.VerticalCenter);
                Say(g, scan.Done ? Theme.Size(scan.Kinds[i]) : "...", F(12.5), Theme.Muted, R(x + half - P(70), ry, P(70), row), TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            }
            return y + row * 4;
        }

        void Foot(Graphics g, Rectangle r)
        {
            string first, second;
            if (over != null)
            {
                first = over.Name;
                second = Theme.Size(over.Size) + "  \u00B7  " + Share(over.Size) + "  \u00B7  " + (over.Folder ? "mostly " : "") + Names[(int)over.Kind].ToLowerInvariant() + (over.Name == "Hidden by Windows" ? "" : over.Folder ? "  \u00B7  click to look inside" : "  \u00B7  click to find the file");
            }
            else if (overRest > 0) { first = "Lots of smaller things"; second = Theme.Size(overRest) + "  \u00B7  " + Share(overRest); }
            else if (scanning) { first = "Scanning: " + scan.Files.ToString("#,0") + " files so far"; second = GameHint(); }
            else { first = scan.Files.ToString("#,0") + " files"; second = "Scanned " + Theme.Ago(scan.Finished).ToLowerInvariant(); }
            Say(g, first, F(13), Theme.Text, R(r.X, r.Y + P(9), r.Width, P(18)));
            Say(g, second, F(12), Theme.Muted, R(r.X, r.Y + P(28), r.Width, P(18)));
        }

        string GameHint() { return "Blocks keep changing until it's done"; }

        string Share(long size) { return (size * 100.0 / Math.Max(1, at.Size)).ToString("0.#") + "% of this folder"; }

        void Map(Graphics g, Node folder, Rectangle area, int depth)
        {
            // While scanning, the list is still unsorted and sizes are growing.
            var kids = folder.Kids == null ? new List<Node>() : scan.Done ? folder.Kids : folder.Kids.Where(k => k.Size > 0).OrderByDescending(k => k.Size).Take(40).ToList();
            var sizes = kids.Select(k => Math.Max(1, Interlocked.Read(ref k.Size))).ToList();
            long rest = Math.Max(0, folder.Size - sizes.Sum());
            if (rest > 0) sizes.Add(rest);
            Rectangle[] boxes = Squares(sizes, area);
            for (int i = 0; i < boxes.Length; i++)
            {
                Rectangle b = boxes[i];
                int gap = depth == 0 ? P(2) : 1;
                b = R(b.X, b.Y, b.Width - gap, b.Height - gap);
                if (b.Width < 3 || b.Height < 3) continue;
                if (i >= kids.Count)
                {
                    Fill(g, Theme.Panel, b, depth == 0 ? P(3) : 0);
                    if (Over(b)) { over = null; overRest = rest; Spotted(b, null); }
                    if (b.Width > P(60) && b.Height > P(20)) Say(g, "Smaller things", F(11.5), Theme.Faint, R(b.X + P(6), b.Y + P(3), b.Width - P(10), P(16)));
                    continue;
                }
                Block(g, kids[i], b, depth);
            }
        }

        /// <summary>A folder holding little besides one other folder is skipped, so there's always something to look at.</summary>
        Node Inside(Node n)
        {
            while (scan.Done && n.Folder && n.Kids.Count > 0 && n.Kids[0].Folder && n.Kids[0].Size > n.Size * .95) n = n.Kids[0];
            return n;
        }

        Node Up(Node n)
        {
            Node up = n.Parent;
            while (up.Parent != null && Inside(up) == Inside(n)) up = up.Parent;
            return up;
        }

        void Block(Graphics g, Node n, Rectangle b, int depth)
        {
            string name = n.Name;
            for (Node end = Inside(n); n != end; name += " \\ " + n.Name) n = n.Kids[0];
            bool hot = Over(b);
            Color hue = Colors[(int)n.Kind];
            Fill(g, Theme.Mix(Theme.Back, hue, (depth == 0 ? .42 : .56) + (hot ? .12 : 0)), b, depth == 0 ? P(3) : 0);
            if (depth == 0) Fill(g, hue, R(b.X, b.Y, Math.Min(P(3), b.Width), b.Height));
            if (hot) { over = n; overRest = 0; }
            Spotted(b, () => Choose(n), null, p => Reveal(n));

            int inset = depth == 0 ? P(9) : P(5), line = P(16);
            bool named = b.Width > P(38) && b.Height > line + P(2);
            if (named)
            {
                string size = Theme.Size(n.Size);
                int sw = Wide(g, size, F(11.5));
                bool both = b.Width > P(120) + sw;
                Say(g, name, F(11.5), Theme.Text, R(b.X + inset, b.Y + P(3), b.Width - inset - P(4) - (both ? sw + P(6) : 0), line));
                if (both) Say(g, size, F(11.5), Theme.Text, R(b.Right - sw - P(6), b.Y + P(3), sw, line));
            }
            if (depth == 0 && n.Folder && named && b.Width > P(90) && b.Height > P(64))
                Map(g, n, R(b.X + P(7), b.Y + P(22), b.Width - P(10), b.Height - P(25)), 1);
        }

        void Choose(Node n)
        {
            if (n.Name == "Hidden by Windows" && !n.Folder) return;
            if (n.Folder && n.Kids != null && n.Size > 0) at = n; else Reveal(n);
        }

        static void Reveal(Node n)
        {
            if (n.Parent != null) Process.Start("explorer.exe", "/select,\"" + n.FullPath + "\"");
        }

        /// <summary>Lays out sizes as blocks that stay as square as possible. Sizes must go from big to small.</summary>
        public static Rectangle[] Squares(List<long> sizes, Rectangle area)
        {
            var result = new Rectangle[sizes.Count];
            double total = sizes.Sum(s => (double)s);
            if (total <= 0 || area.Width <= 0 || area.Height <= 0) return result;
            double scale = (double)area.Width * area.Height / total, x = area.X, y = area.Y, w = area.Width, h = area.Height;
            int i = 0;
            while (i < sizes.Count)
            {
                double side = Math.Min(w, h), sum = 0, worst = double.MaxValue;
                int end = i;
                while (end < sizes.Count)
                {
                    double next = sum + sizes[end] * scale, big = sizes[i] * scale, small = sizes[end] * scale;
                    double ratio = Math.Max(side * side * big / (next * next), next * next / (side * side * small));
                    if (end > i && ratio > worst) break;
                    worst = ratio;
                    sum = next;
                    end++;
                }
                double thick = side <= 0 ? 0 : sum / side, along = 0;
                for (; i < end; i++)
                {
                    double len = thick <= 0 ? 0 : sizes[i] * scale / thick;
                    result[i] = w >= h
                        ? Rectangle.FromLTRB((int)Math.Round(x), (int)Math.Round(y + along), (int)Math.Round(x + thick), (int)Math.Round(y + along + len))
                        : Rectangle.FromLTRB((int)Math.Round(x + along), (int)Math.Round(y), (int)Math.Round(x + along + len), (int)Math.Round(y + thick));
                    along += len;
                }
                if (w >= h) { x += thick; w -= thick; } else { y += thick; h -= thick; }
                if (w <= 0 || h <= 0) break;
            }
            return result;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (scan != null) scan.Stop();
            refresh.Dispose();
            base.OnFormClosed(e);
        }
    }
}
