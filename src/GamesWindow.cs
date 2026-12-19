using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Burrow
{
    /// <summary>The games app: every game on the PC, the hours on each account, and a button to play.</summary>
    class GamesWindow : Surface
    {
        public static readonly string Title = "Burrow - Games" + Store.Tag;

        class Art { public Image Picture; public Color Tint = Theme.Hover; public bool Cover; }

        readonly TextBox search = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Hover, ForeColor = Theme.Text };
        readonly Dictionary<string, Art> art = new Dictionary<string, Art>();
        readonly Dictionary<string, Image> heroes = new Dictionary<string, Image>();
        Hours hours;
        DateTime loaded;
        string page = "games", filter = "Installed", sort = "Recent";
        string detail, starting;
        int backTo;

        public GamesWindow()
        {
            Text = Title;
            StartPosition = FormStartPosition.CenterScreen;
            Load_();
            search.TextChanged += (s, e) => { Offset = 0; Invalidate(); };
            Controls.Add(search);
        }

        protected override void OnScaled()
        {
            search.Font = F(14);
            MinimumSize = new Size(P(820), P(560));
            Rectangle area = Screen.FromHandle(Handle).WorkingArea;
            Size = new Size(Math.Min(P(1160), area.Width), Math.Min(P(780), area.Height));
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        }

        void Load_() { hours = new Hours(); loaded = DateTime.UtcNow; Invalidate(); }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (DateTime.UtcNow - loaded > TimeSpan.FromSeconds(20)) Load_();
        }

        GameRow Current { get { return detail == null ? null : hours.Rows.FirstOrDefault(r => r.Game.Key == detail); } }

        // ---- drawing ----

        protected override void Draw(Graphics g, int w, int h)
        {
            int side = P(196);
            GameRow row = Current;
            Sidebar(g, side, h);
            bool searching = page == "games" && row == null;
            if (search.Visible != searching) search.Visible = searching;
            Rectangle main = R(side, 0, w - side, h);
            if (page == "accounts") AccountsPage(g, main);
            else if (row != null) GamePage(g, main, row);
            else GamesPage(g, main);
        }

        void Sidebar(Graphics g, int w, int h)
        {
            Fill(g, Theme.Panel, R(0, 0, w, h));
            Say(g, "Burrow", D(22), Theme.Text, R(P(20), P(18), w, P(32)), TextFormatFlags.VerticalCenter);
            int y = P(66);
            y = Nav(g, "\uE7FC", "Games", null, y, w, page == "games", () => { page = "games"; detail = null; Offset = 0; });
            y = Nav(g, "\uE716", "Accounts", null, y, w, page == "accounts", () => { page = "accounts"; Offset = 0; });
            y += P(14);
            y = Nav(g, "\uEDA2", "Storage", Agent.KeyName("storage"), y, w, false, () => Agent.Tell("storage"));
            Nav(g, "\uE77F", "Clipboard", Agent.KeyName("clipboard"), y, w, false, () => Agent.Tell("clipboard"));
            Nav(g, "\uE710", "Add a game", null, h - P(92), w, false, AddGame);
            Nav(g, "\uE713", "Settings", null, h - P(52), w, false, () => Agent.Tell("settings"));
        }

        int Nav(Graphics g, string glyph, string text, string keys, int y, int w, bool on, Action click)
        {
            Rectangle r = R(P(10), y, w - P(20), P(36));
            if (on || Over(r)) Fill(g, on ? Theme.Line : Theme.Hover, r, P(6));
            Say(g, glyph, F(15, false, "Segoe MDL2 Assets"), on ? Theme.Text : Theme.Muted, R(r.X + P(11), y, P(20), r.Height), TextFormatFlags.VerticalCenter);
            Say(g, text, F(14), on || Over(r) ? Theme.Text : Theme.Muted, R(r.X + P(40), y, r.Width - P(44), r.Height), TextFormatFlags.VerticalCenter);
            if (keys != null) Say(g, keys, F(10.5), Theme.Faint, R(r.X + P(100), y, r.Width - P(108), r.Height), TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            Spotted(r, click);
            return y + P(40);
        }

        List<GameRow> Listed()
        {
            string find = search.Text.Trim();
            IEnumerable<GameRow> rows = hours.Rows.Where(r => find == "" || r.Game.Name.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0);
            rows = filter == "Hidden" ? rows.Where(r => r.Hidden) : rows.Where(r => !r.Hidden && (filter == "All" || r.Game.Installed));
            return (sort == "Hours" ? rows.OrderByDescending(r => r.Total) : sort == "Name" ? rows.OrderBy(r => r.Game.Name) : rows.OrderByDescending(r => r.Playing).ThenByDescending(r => r.Last)).ThenBy(r => r.Game.Name).ToList();
        }

        void GamesPage(Graphics g, Rectangle m)
        {
            int pad = P(28), w = m.Width - pad * 2, x = m.X + pad, y = P(22);

            // The last two weeks, across every game.
            double[] days = Hours.Days(hours.Sessions, 14);
            double week = days.Skip(7).Sum();
            Say(g, "Last 7 days", F(13), Theme.Muted, R(x, y, P(200), P(20)));
            Say(g, Theme.Hours(week), D(38), Theme.Text, R(x, y + P(20), P(230), P(48)), TextFormatFlags.VerticalCenter);
            GameRow top = hours.Rows.Where(r => r.Sessions.Count > 0).OrderByDescending(r => Hours.Days(r.Sessions, 7).Sum()).FirstOrDefault();
            string note = week < 30 ? "Counting starts now. Play something!" : "Mostly " + top.Game.Name;
            Say(g, note, F(13), Theme.Muted, R(x, y + P(70), P(230), P(20)));
            Chart(g, R(x + P(250), y, w - P(250), P(96)), days);
            y += P(116);

            int cx = x;
            var filters = new List<string> { "Installed", "All" };
            if (hours.Rows.Any(r => r.Hidden)) filters.Add("Hidden"); else if (filter == "Hidden") filter = "Installed";
            foreach (string f in filters) { string pick = f; cx = Chip(g, f, cx, y, filter == f, () => { filter = pick; Offset = 0; }); }
            cx += P(14);
            foreach (string s in new[] { "Recent", "Hours", "Name" }) { string pick = s; cx = Chip(g, s, cx, y, sort == s, () => { sort = pick; Offset = 0; }); }
            Rectangle box = R(Math.Max(cx + P(12), m.Right - pad - P(220)), y, P(220), P(32));
            box.Width = m.Right - pad - box.X;
            Fill(g, Theme.Hover, box, P(6));
            Say(g, "\uE721", F(13, false, "Segoe MDL2 Assets"), Theme.Muted, R(box.X + P(10), box.Y, P(16), box.Height), TextFormatFlags.VerticalCenter);
            var at = R(box.X + P(32), box.Y + (box.Height - search.PreferredHeight) / 2, box.Width - P(40), search.PreferredHeight);
            if (search.Bounds != at) search.Bounds = at;
            y += P(46);

            List<GameRow> rows = Listed();
            if (rows.Count == 0)
            {
                Say(g, search.Text != "" ? "No game matches that." : "No games found yet. Use \"Add a game\" to pick one yourself.", F(14), Theme.Muted, R(x, y + P(40), w, P(30)), TextFormatFlags.HorizontalCenter);
                return;
            }
            int gap = P(18), fit = Math.Max(2, (w + gap) / (P(158) + gap)), cw = (w - gap * (fit - 1)) / fit, ch = cw * 3 / 2, full = ch + P(58);
            Rectangle area = R(m.X, y, m.Width, m.Height - y);
            BeginScroll(g, area);
            for (int i = 0; i < rows.Count; i++)
            {
                Rectangle r = R(x + i % fit * (cw + gap), y + i / fit * full - Offset, cw, ch);
                if (r.Bottom + P(50) > area.Y && r.Y < area.Bottom) Card(g, rows[i], r);
            }
            EndScroll(g, (rows.Count + fit - 1) / fit * full);
        }

        int Chip(Graphics g, string text, int x, int y, bool on, Action click)
        {
            Rectangle r = R(x, y, Wide(g, text, F(13)) + P(22), P(32));
            if (on || Over(r)) Fill(g, on ? Theme.Line : Theme.Hover, r, P(6));
            Say(g, text, F(13), on ? Theme.Text : Theme.Muted, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Spotted(r, click);
            return r.Right + P(4);
        }

        void Card(Graphics g, GameRow row, Rectangle r)
        {
            Game game = row.Game;
            Art a = ArtOf(row);
            bool over = Over(R(r.X, r.Y, r.Width, r.Height + P(44)));
            using (GraphicsPath shape = Round(r, P(8)))
            {
                using (var b = new SolidBrush(Theme.Mix(Theme.Panel, a.Tint, .38))) g.FillPath(b, shape);
                if (a.Picture != null && a.Cover) using (var b = Cover(a.Picture, r)) g.FillPath(b, shape);
                else if (a.Picture != null)
                {
                    int size = Math.Min(r.Width / 2, P(96));
                    g.DrawImage(a.Picture, r.X + (r.Width - size) / 2, r.Y + (r.Height - size) / 2, size, size);
                }
                else Say(g, "\uE7FC", F(34, false, "Segoe MDL2 Assets"), Theme.Faint, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                if (over) using (var pen = new Pen(Theme.Text, P(1.5))) g.DrawPath(pen, shape);
            }
            Spotted(R(r.X, r.Y, r.Width, r.Height + P(44)), () => { backTo = Offset; detail = game.Key; Offset = 0; }, null, p => CardMenu(row, p));
            if (over && game.Launch != null && game.Installed)
            {
                string text = starting == game.Key ? "Starting..." : "Play";
                int bw = Wide(g, text, F(13, true)) + P(28);
                Press(g, text, r.X + (r.Width - bw) / 2, r.Bottom - P(46), () => Play(game), true);
            }
            Say(g, game.Name, F(13.5), Theme.Text, R(r.X, r.Bottom + P(8), r.Width, P(19)));
            string about = row.Playing ? "Playing now" : row.Total < 30 ? "Not counted yet" : Theme.Hours(row.Total);
            Say(g, about, F(12.5), row.Playing ? Theme.Accent : Theme.Muted, R(r.X, r.Bottom + P(27), r.Width, P(18)));
        }

        static TextureBrush Cover(Image image, Rectangle r)
        {
            float scale = Math.Max(r.Width / (float)image.Width, r.Height / (float)image.Height);
            var b = new TextureBrush(image, WrapMode.Clamp);
            b.TranslateTransform(r.X + (r.Width - image.Width * scale) / 2, r.Y + (r.Height - image.Height * scale) / 2);
            b.ScaleTransform(scale, scale);
            return b;
        }

        // ---- one game ----

        void GamePage(Graphics g, Rectangle m, GameRow row)
        {
            Game game = row.Game;
            int pad = P(28), x = m.X + pad, w = m.Width - pad * 2, top = P(210);
            Rectangle hero = R(m.X, 0, m.Width, top);
            Art a = ArtOf(row);
            Fill(g, Theme.Mix(Theme.Back, a.Tint, .3), hero);
            Image wide = Hero(game.Key);
            if (wide != null)
            {
                g.SetClip(hero);
                float scale = Math.Max(hero.Width / (float)wide.Width, hero.Height / (float)wide.Height);
                g.DrawImage(wide, hero.X + (hero.Width - wide.Width * scale) / 2, (hero.Height - wide.Height * scale) / 2, wide.Width * scale, wide.Height * scale);
                g.ResetClip();
            }
            using (var shade = new LinearGradientBrush(new Rectangle(hero.X, hero.Y - 1, hero.Width, hero.Height + 2), Color.FromArgb(90, Theme.Back), Theme.Back, 90f)) g.FillRectangle(shade, hero);
            Press(g, "\u2190  All games", x, P(18), () => { detail = null; Offset = backTo; });
            Say(g, game.Name, D(32), Theme.Text, R(x, P(92), w, P(44)), TextFormatFlags.VerticalCenter);
            int bx = x;
            if (game.Launch != null && game.Installed) bx = Press(g, starting == game.Key ? "Starting..." : "Play", x, P(146), () => Play(game), true) + P(12);
            Say(g, game.Launcher + (game.Installed ? "" : "  \u00B7  not installed"), F(13), Theme.Muted, R(bx, P(146), w - bx + x, P(32)), TextFormatFlags.VerticalCenter);

            BeginScroll(g, R(m.X, top, m.Width, m.Height - top));
            int y = top + P(6) - Offset;
            int col = w / 4;
            Stat(g, "Total", Theme.Hours(row.Total), x, y, col);
            Stat(g, "Last 7 days", Theme.Hours(Hours.Days(row.Sessions, 7).Sum()), x + col, y, col);
            Stat(g, "Last played", row.Playing ? "Now" : Theme.Ago(row.Last), x + col * 2, y, col);
            double played = row.Sessions.Sum(s => s.Seconds);
            if (played > 60) Stat(g, "Time on screen", (Math.Min(1, row.Sessions.Sum(s => s.Focus) / played) * 100).ToString("0") + "%", x + col * 3, y, col);
            y += P(76);

            Say(g, "By account", F(15, true), Theme.Text, R(x, y, w, P(22)));
            y += P(32);
            List<string> accounts = hours.AccountsFor(row);
            double most = Math.Max(1, row.ByAccount.Count == 0 ? 1 : row.ByAccount.Values.Max());
            foreach (string key in accounts)
            {
                double s;
                row.ByAccount.TryGetValue(key, out s);
                AccountLine(g, x, y, w, key, s, most, row);
                y += P(44);
            }
            if (accounts.Count == 0) { Say(g, "No accounts seen yet. They show up once you play.", F(13), Theme.Muted, R(x, y, w, P(20))); y += P(30); }
            y += P(16);

            Say(g, "Last 30 days", F(15, true), Theme.Text, R(x, y, w, P(22)));
            y += P(30);
            Chart(g, R(x, y, w, P(120)), Hours.Days(row.Sessions, 30));
            y += P(140);

            Say(g, "Sessions", F(15, true), Theme.Text, R(x, y, w, P(22)));
            y += P(30);
            if (row.Sessions.Count == 0) { Say(g, "None yet. Burrow counts from the day you install it" + (Library.Kind(game.Key) == "steam" ? ", and your Steam total is included above." : "."), F(13), Theme.Muted, R(x, y, w, P(20))); y += P(30); }
            foreach (Session s in row.Sessions.Take(50))
            {
                Session pick = s;
                Rectangle line = R(x - P(8), y, w + P(16), P(32));
                if (Over(line)) Fill(g, Theme.Panel, line, P(5));
                DateTime start = s.Start.ToLocalTime();
                Say(g, start.ToString("ddd d MMM") + ", " + start.ToShortTimeString(), F(13), Theme.Text, R(x, y, P(190), P(32)), TextFormatFlags.VerticalCenter);
                Say(g, Theme.Hours(s.Seconds), F(13), Theme.Text, R(x + P(200), y, P(90), P(32)), TextFormatFlags.VerticalCenter);
                Say(g, hours.NameOf(s.Account), F(13), Theme.Muted, R(x + P(300), y, w - P(300), P(32)), TextFormatFlags.VerticalCenter);
                Spotted(line, () => MoveMenu(row, pick, Mouse), "Click if this was a different account", p => MoveMenu(row, pick, p));
                y += P(34);
            }
            EndScroll(g, y + Offset - top + P(20));
        }

        void Stat(Graphics g, string label, string value, int x, int y, int w)
        {
            Say(g, label, F(12.5), Theme.Muted, R(x, y, w, P(18)));
            Say(g, value, D(24), Theme.Text, R(x, y + P(20), w - P(8), P(34)), TextFormatFlags.VerticalCenter);
        }

        /// <summary>One account's hours as a bar. With a game, it's that game's hours. Without, it's all of them.</summary>
        void AccountLine(Graphics g, int x, int y, int w, string key, double seconds, double most, GameRow row)
        {
            int icons = P(60);
            Say(g, hours.NameOf(key), F(13.5), Theme.Text, R(x, y, w - P(90) - icons, P(20)));
            Say(g, seconds < 30 ? "0m" : Theme.Hours(seconds), F(13.5), seconds < 30 ? Theme.Muted : Theme.Text, R(x + w - P(90) - icons, y, P(90), P(20)), TextFormatFlags.Right);
            if (key != "") IconButton(g, "\uE70F", R(x + w - P(54), y - P(2), P(26), P(26)), "Rename this account", () => Rename(key));
            if (row != null) IconButton(g, "\uE710", R(x + w - P(26), y - P(2), P(26), P(26)), "Add hours from before Burrow", () => PastHours(row, key));
            Rectangle bar = R(x, y + P(25), w - icons, P(6));
            Fill(g, Theme.Panel, bar, P(3));
            if (seconds >= 30) Fill(g, Theme.Accent, R(bar.X, bar.Y, Math.Max(P(6), (int)(bar.Width * seconds / most)), bar.Height), P(3));
        }

        /// <summary>Hours per day, today on the right. Point at a day to read it.</summary>
        void Chart(Graphics g, Rectangle r, double[] days)
        {
            double most = days.Max() / 3600;
            double scale = new[] { 1.0, 2, 4, 6, 8, 12, 16, 24 }.First(n => n >= most || n == 24);
            int floor = r.Bottom - P(20), head = r.Y + P(18), tall = floor - head;
            using (var line = new Pen(Theme.Line)) { g.DrawLine(line, r.X, head, r.Right, head); g.DrawLine(line, r.X, floor, r.Right, floor); }
            double slot = r.Width / (double)days.Length;
            string say = scale + "h";
            DateTime first = DateTime.Today.AddDays(1 - days.Length);
            for (int i = 0; i < days.Length; i++)
            {
                int left = r.X + (int)(slot * i), wide = (int)(slot * (i + 1)) - (int)(slot * i), bw = Math.Min(wide - P(2), P(24));
                Rectangle hit = R(left, r.Y, wide, r.Height);
                bool over = Over(hit);
                Spotted(hit, null);
                int size = (int)(tall * Math.Min(1, days[i] / 3600 / scale));
                if (days[i] >= 30)
                {
                    size = Math.Max(size, P(2));
                    Rectangle bar = R(left + (wide - bw) / 2, floor - size, bw, size);
                    Color c = over ? Theme.Mix(Theme.Accent, Color.White, .25) : Theme.Accent;
                    Fill(g, c, bar, Math.Min(P(4), size / 2));
                    Fill(g, c, R(bar.X, bar.Y + size / 2, bar.Width, size - size / 2)); // square at the bottom
                }
                DateTime day = first.AddDays(i);
                if (over) say = (i == days.Length - 1 ? "Today" : day.ToString("ddd d MMM")) + ": " + Theme.Hours(days[i]);
                bool label = days.Length <= 14 ? true : (days.Length - 1 - i) % 7 == 0;
                if (label) Say(g, days.Length <= 14 ? day.ToString("ddd").Substring(0, 2) : i == days.Length - 1 ? "Today" : day.ToString("d MMM"), F(11), over ? Theme.Text : Theme.Faint, R(left - P(20), floor + P(4), wide + P(40), P(16)), TextFormatFlags.HorizontalCenter);
            }
            Say(g, say, F(11.5), say == scale + "h" ? Theme.Faint : Theme.Text, R(r.X, r.Y, r.Width, P(16)), TextFormatFlags.Right);
        }

        // ---- accounts ----

        void AccountsPage(Graphics g, Rectangle m)
        {
            int pad = P(28), x = m.X + pad, w = m.Width - pad * 2;
            Say(g, "Accounts", D(28), Theme.Text, R(x, P(22), w, P(40)), TextFormatFlags.VerticalCenter);
            Say(g, "Some launchers only give an ID, so rename those to tell them apart.", F(13), Theme.Muted, R(x, P(64), w, P(20)));
            int top = P(100);
            BeginScroll(g, R(m.X, top, m.Width, m.Height - top));
            int y = top - Offset;
            var totals = new Dictionary<string, double>();
            foreach (Account a in hours.Accounts) totals[a.Key] = 0;
            foreach (GameRow r in hours.Rows) foreach (var p in r.ByAccount) { double t; totals.TryGetValue(p.Key, out t); totals[p.Key] = t + p.Value; }
            double most = Math.Max(1, totals.Count == 0 ? 1 : totals.Values.Max());
            foreach (var group in totals.GroupBy(t => Hours.LauncherOf(t.Key)).OrderByDescending(t => t.Sum(a => a.Value)))
            {
                Say(g, group.Key, F(15, true), Theme.Text, R(x, y + P(8), w, P(22)));
                y += P(42);
                foreach (var t in group.OrderByDescending(a => a.Value))
                {
                    string key = t.Key;
                    AccountLine(g, x, y, w, key, t.Value, most, null);
                    var best = hours.Rows.Where(r => r.ByAccount.ContainsKey(key) && r.ByAccount[key] >= 30).OrderByDescending(r => r.ByAccount[key]).Take(3).Select(r => r.Game.Name + " " + Theme.Hours(r.ByAccount[key]));
                    Account known = hours.Accounts.FirstOrDefault(a => a.Key == key);
                    string about = string.Join("  \u00B7  ", best);
                    if (about == "") about = "Nothing counted yet";
                    // The date is often the easiest way to tell which account an ID is.
                    if (known != null && known.LastUsed > DateTime.MinValue) about += "  \u00B7  last used " + Theme.Ago(known.LastUsed);
                    Say(g, about, F(12.5), Theme.Muted, R(x, y + P(36), w - P(60), P(20)));
                    y += P(72);
                }
                y += P(8);
            }
            if (totals.Count == 0) Say(g, "No accounts found yet. They show up once you play.", F(13), Theme.Muted, R(x, y, w, P(20)));
            EndScroll(g, y + Offset - top + P(20));
        }

        // ---- actions ----

        void Play(Game game)
        {
            try
            {
                string folder = game.Launch.Length > 2 && game.Launch[1] == ':' ? Path.GetDirectoryName(game.Launch) : "";
                Process.Start(new ProcessStartInfo(game.Launch, game.Args ?? "") { UseShellExecute = true, WorkingDirectory = folder });
            }
            catch (Win32Exception e)
            {
                if (e.NativeErrorCode != 1223) MessageBox.Show(this, game.Name + " couldn't be started.\n\n" + e.Message, "Burrow", MessageBoxButtons.OK, MessageBoxIcon.Warning); // 1223: they said no to the admin prompt
                return;
            }
            starting = game.Key;
            var t = new System.Windows.Forms.Timer { Interval = 6000 };
            t.Tick += (s, e) => { t.Dispose(); starting = null; if (!IsDisposed) Invalidate(); };
            t.Start();
        }

        void CardMenu(GameRow row, Point at)
        {
            Game game = row.Game;
            var items = new List<ToolStripItem>();
            if (game.Launch != null && game.Installed) items.Add(Item("Play", () => Play(game)));
            string folder = game.Folder == null ? null : File.Exists(game.Folder) ? Path.GetDirectoryName(game.Folder) : game.Folder;
            if (folder != null && Directory.Exists(folder)) items.Add(Item("Open its folder", () => Process.Start("explorer.exe", "\"" + folder + "\"")));
            items.Add(Item("Rename", () =>
            {
                string name = AskForm.Ask(this, "Rename game", "Give two entries the same name to join their hours. Leave it empty for the original name.", game.Name);
                if (name != null) Change(() => Store.SetMap("game-names.tsv", game.Key, name == "" ? null : name));
            }));
            items.Add(Item(row.Hidden ? "Show in the list again" : "Hide from the list", () => Change(() => Store.SetMap("hidden.tsv", game.Key, row.Hidden ? null : "1"))));
            if (Library.Kind(game.Key) == "own") items.Add(Item("Remove this game", () => Change(() => Store.SetMap("custom.tsv", game.Folder, null))));
            ShowMenu(at, items.ToArray());
        }

        void Change(Action save)
        {
            save();
            Load_();
            Agent.Tell("reload");
        }

        void AddGame()
        {
            using (var pick = new OpenFileDialog { Title = "Choose the game's program", Filter = "Programs|*.exe" })
            {
                if (pick.ShowDialog(this) != DialogResult.OK) return;
                string name = FileVersionInfo.GetVersionInfo(pick.FileName).ProductName;
                name = AskForm.Ask(this, "Add a game", "What's it called?", string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(pick.FileName) : name.Trim());
                if (string.IsNullOrEmpty(name)) return;
                Change(() => Store.SetMap("custom.tsv", pick.FileName, name));
            }
        }

        void Rename(string key)
        {
            string name = AskForm.Ask(this, "Rename account", "What do you call this account? Leave it empty for the original name.", hours.NameOf(key));
            if (name != null) Change(() => Store.SetMap("accounts.tsv", key, name == "" ? null : name));
        }

        void PastHours(GameRow row, string account)
        {
            string id = row.Game.Key + "|" + account, saved;
            double had = 0, n;
            if (Store.Map("past-hours.tsv").TryGetValue(id, out saved)) double.TryParse(saved, NumberStyles.Float, CultureInfo.InvariantCulture, out had);
            string answer = AskForm.Ask(this, "Add past hours", "Hours " + hours.NameOf(account) + " already had before Burrow started counting:", had > 0 ? (had / 3600).ToString("0.#") : "");
            if (answer == null) return;
            if (answer == "") { Change(() => Store.SetMap("past-hours.tsv", id, null)); return; }
            if (!double.TryParse(answer, out n) || n < 0 || n > 200000) { MessageBox.Show(this, "Type a number of hours, like 350.", "Burrow", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            Change(() => Store.SetMap("past-hours.tsv", id, (n * 3600).ToString("0", CultureInfo.InvariantCulture)));
        }

        void MoveMenu(GameRow row, Session s, Point at)
        {
            var items = new List<ToolStripItem> { new ToolStripLabel("Played on") { ForeColor = Theme.Faint } };
            items.AddRange(hours.AccountsFor(row).Where(k => k != "" && k != s.Account).Select(k => Item(hours.NameOf(k), () => Change(() => Reassign(s, k)))));
            items.Add(Item("Another account...", () =>
            {
                string name = AskForm.Ask(this, "Another account", "What do you call that account?", "");
                if (!string.IsNullOrEmpty(name)) Change(() => { string key = Library.Kind(row.Game.Key) + ":my-" + name.ToLowerInvariant(); Store.SetMap("accounts.tsv", key, name); Reassign(s, key); });
            }));
            ShowMenu(at, items.ToArray());
        }

        static void Reassign(Session s, string account)
        {
            string old = s.Line();
            s.Account = account;
            Store.Update(Tracker.Done, lines => lines.Select(l => l == old ? s.Line() : l));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if ((key == Keys.Escape || key == (Keys.Alt | Keys.Left)) && detail != null) { detail = null; Offset = backTo; Invalidate(); return true; }
            if (key == Keys.PageDown || key == Keys.PageUp) { ScrollTo(Offset + (key == Keys.PageDown ? 1 : -1) * P(420)); return true; }
            if (key == Keys.F5) { Load_(); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }

        // ---- pictures ----

        Art ArtOf(GameRow row)
        {
            string key = row.Game.Key;
            Art a;
            if (art.TryGetValue(key, out a)) return a;
            art[key] = a = new Art();
            Game game = row.Game;
            ThreadPool.QueueUserWorkItem(x =>
            {
                string cover = Library.SteamArt(key, "library_600x900.jpg", "library_capsule.jpg");
                Image picture = cover == null ? BigIcon(game.IconFile) : Shrink(cover, 400);
                if (picture == null) return;
                Color tint = Average((Bitmap)picture);
                Later(() => { a.Picture = picture; a.Cover = cover != null; a.Tint = tint; });
            });
            return a;
        }

        Image Hero(string key)
        {
            Image i;
            if (heroes.TryGetValue(key, out i)) return i;
            heroes[key] = null;
            ThreadPool.QueueUserWorkItem(x =>
            {
                string file = Library.SteamArt(key, "library_hero.jpg");
                Image picture = file == null ? null : Shrink(file, 1400);
                if (picture != null) Later(() => heroes[key] = picture);
            });
            return null;
        }

        void Later(Action set)
        {
            try { BeginInvoke((Action)(() => { set(); Invalidate(); })); }
            catch (InvalidOperationException) { } // The window was closed first.
        }

        static Image Shrink(string file, int width)
        {
            try
            {
                using (Image full = Image.FromFile(file))
                {
                    int w = Math.Min(width, full.Width), h = full.Height * w / full.Width;
                    var small = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(full, 0, 0, w, h); }
                    return small;
                }
            }
            catch (OutOfMemoryException) { return null; } // What Windows reports for a damaged picture.
            catch (IOException) { return null; }
        }

        static Image BigIcon(string file)
        {
            if (file == null || !File.Exists(file)) return null;
            var icons = new IntPtr[1];
            if (Native.PrivateExtractIcons(file, 0, 256, 256, icons, new uint[1], 1, 0) == 0 || icons[0] == IntPtr.Zero) return null;
            try { using (Icon i = Icon.FromHandle(icons[0])) return i.ToBitmap(); }
            finally { Native.DestroyIcon(icons[0]); }
        }

        static Color Average(Bitmap b)
        {
            double r = 0, gr = 0, bl = 0, n = 0;
            for (int x = 0; x < b.Width; x += Math.Max(1, b.Width / 24))
                for (int y = 0; y < b.Height; y += Math.Max(1, b.Height / 24))
                {
                    Color c = b.GetPixel(x, y);
                    double weight = c.A / 255.0 * (.05 + c.GetSaturation()); // Colourful parts say more than black or white ones.
                    r += c.R * weight; gr += c.G * weight; bl += c.B * weight; n += weight;
                }
            return n == 0 ? Theme.Hover : Color.FromArgb((int)(r / n), (int)(gr / n), (int)(bl / n));
        }
    }
}
