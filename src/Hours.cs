using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Burrow
{
    class GameRow
    {
        public Game Game;
        public readonly Dictionary<string, double> ByAccount = new Dictionary<string, double>();
        public List<Session> Sessions = new List<Session>();
        public DateTime Last;
        public bool Playing, Hidden;
        public double Total { get { return ByAccount.Values.Sum(); } }
    }

    /// <summary>Puts together installed games, counted sessions, Steam's own totals and hours typed in by hand.</summary>
    class Hours
    {
        public readonly List<GameRow> Rows = new List<GameRow>();
        public readonly List<Session> Sessions = new List<Session>();
        public readonly List<Account> Accounts;
        readonly Dictionary<string, string> custom, seen;

        public Hours()
        {
            List<Game> games = Library.Discover();
            custom = Store.Map("accounts.tsv");
            seen = Store.Map("account-names.tsv");
            Accounts = Library.KnownAccounts(games);
            foreach (Game g in games) Rows.Add(new GameRow { Game = g });

            Sessions.AddRange(Store.Read(Tracker.Done).Select(Session.Parse).Where(s => s != null));
            var open = Store.Read(Tracker.Open).Select(Session.Parse).Where(s => s != null).ToList();
            Sessions.AddRange(open);

            foreach (var group in Sessions.GroupBy(s => s.Key))
            {
                Session newest = group.OrderByDescending(s => s.End).First();
                GameRow row = Row(group.Key, newest.Name, newest.Launcher);
                row.Sessions = group.OrderByDescending(s => s.Start).ToList();
                row.Last = newest.End;
                foreach (Session s in group) Add(row, s.Account, s.Seconds);
            }
            // A saved session in progress is at most five minutes old.
            foreach (Session s in open) if (DateTime.UtcNow - s.End < TimeSpan.FromMinutes(6)) Row(s.Key, s.Name, s.Launcher).Playing = Playing();

            // Steam's total already includes what Burrow counted, so take the larger one instead of adding them.
            foreach (SteamTime t in Library.SteamTimes())
            {
                GameRow row = Row("steam:" + t.AppId, null, "Steam");
                double counted;
                row.ByAccount.TryGetValue(t.Account, out counted);
                row.ByAccount[t.Account] = Math.Max(counted, t.Seconds);
                if (t.Last > row.Last) row.Last = t.Last;
            }
            foreach (var past in Store.Map("past-hours.tsv"))
            {
                int bar = past.Key.LastIndexOf('|');
                double seconds;
                GameRow row = bar < 0 ? null : Rows.FirstOrDefault(r => r.Game.Key == past.Key.Substring(0, bar));
                if (row != null && double.TryParse(past.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) Add(row, past.Key.Substring(bar + 1), seconds);
            }
            var renamed = Store.Map("game-names.tsv");
            foreach (GameRow r in Rows) { string name; if (renamed.TryGetValue(r.Game.Key, out name)) r.Game.Name = name; }
            Merge();
            var hidden = Store.Map("hidden.tsv");
            foreach (GameRow r in Rows) r.Hidden = hidden.ContainsKey(r.Game.Key);
            foreach (string key in Rows.SelectMany(r => r.ByAccount.Keys).Distinct()) if (key != "" && !Accounts.Any(a => a.Key == key)) Accounts.Add(new Account { Key = key });
        }

        /// <summary>The same game on two launchers is one game here, with each account's hours kept apart.</summary>
        void Merge()
        {
            foreach (var same in Rows.GroupBy(r => new string(r.Game.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant()).Where(s => s.Key != "" && s.Count() > 1).ToList())
            {
                if (same.Count(r => r.Game.Installed) > 1) continue; // Two copies to play from stay separate.
                GameRow main = same.OrderByDescending(r => r.Game.Installed).ThenByDescending(r => r.Last).First();
                foreach (GameRow r in same.Where(r => r != main))
                {
                    foreach (var a in r.ByAccount) Add(main, a.Key, a.Value);
                    main.Sessions = main.Sessions.Concat(r.Sessions).OrderByDescending(s => s.Start).ToList();
                    if (r.Last > main.Last) main.Last = r.Last;
                    main.Playing |= r.Playing;
                    Rows.Remove(r);
                }
            }
        }

        static bool Playing() { return Native.FindWindow(null, Agent.Title) != IntPtr.Zero; }

        static void Add(GameRow row, string account, double seconds)
        {
            double had;
            row.ByAccount.TryGetValue(account, out had);
            row.ByAccount[account] = had + seconds;
        }

        GameRow Row(string key, string name, string launcher)
        {
            GameRow row = Rows.FirstOrDefault(r => r.Game.Key == key);
            if (row == null)
            {
                if (name == null) name = Library.SteamName(key.Substring(6)) ?? (key[6] == '-' ? "Added to Steam (" + key.Substring(7) + ")" : "Steam game " + key.Substring(6));
                Rows.Add(row = new GameRow { Game = new Game { Key = key, Name = name, Launcher = launcher, Installed = false, Launch = Library.Kind(key) == "steam" ? "steam://rungameid/" + key.Substring(6) : null } });
            }
            return row;
        }

        public string NameOf(string account)
        {
            string name;
            if (account == "") return "Account not known";
            if (custom.TryGetValue(account, out name)) return name;
            Account a = Accounts.FirstOrDefault(x => x.Key == account);
            if (a != null && !string.IsNullOrEmpty(a.Name)) return a.Name;
            if (seen.TryGetValue(account, out name)) return name;
            string id = account.Substring(account.IndexOf(':') + 1);
            return LauncherOf(account) + " account " + (id.Length > 5 ? id.Substring(0, 5) : id);
        }

        public static string LauncherOf(string account)
        {
            switch (Library.Kind(account))
            {
                case "steam": return "Steam";
                case "epic": return "Epic Games";
                case "ubi": return "Ubisoft";
                case "riot": return "Riot";
                case "roblox": return "Roblox";
                case "": return "Other";
                default: return "Your own";
            }
        }

        /// <summary>Accounts that could have played this game.</summary>
        public List<string> AccountsFor(GameRow row)
        {
            string kind = Library.Kind(row.Game.Key);
            return row.ByAccount.Keys.Concat(Accounts.Where(a => Library.Kind(a.Key) == kind).Select(a => a.Key)).Distinct()
                .OrderByDescending(k => { double s; row.ByAccount.TryGetValue(k, out s); return s; }).ToList();
        }

        /// <summary>Seconds played on each of the last days, today last. A session past midnight is shared between both days.</summary>
        public static double[] Days(IEnumerable<Session> sessions, int count)
        {
            var days = new double[count];
            DateTime first = DateTime.Today.AddDays(1 - count);
            foreach (Session s in sessions)
            {
                DateTime a = s.Start.ToLocalTime(), b = s.End.ToLocalTime();
                double span = (b - a).TotalSeconds;
                if (b < first || span <= 0) continue;
                for (DateTime d = a.Date; d <= b.Date; d = d.AddDays(1))
                {
                    int i = (int)Math.Round((d - first).TotalDays);
                    if (i < 0 || i >= count) continue;
                    DateTime from = a > d ? a : d, to = b < d.AddDays(1) ? b : d.AddDays(1);
                    days[i] += s.Seconds * (to - from).TotalSeconds / span;
                }
            }
            return days;
        }
    }
}
