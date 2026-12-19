using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Burrow
{
    /// <summary>One stretch of playing, as saved to disk.</summary>
    class Session
    {
        public DateTime Start, End;
        public double Seconds, Focus;
        public string Key, Name, Launcher, Account = "";

        public string Line()
        {
            return string.Join("\t", Start.ToString("o", CultureInfo.InvariantCulture), End.ToString("o", CultureInfo.InvariantCulture),
                Seconds.ToString("0", CultureInfo.InvariantCulture), Focus.ToString("0", CultureInfo.InvariantCulture), Store.Clean(Key), Store.Clean(Name), Store.Clean(Launcher), Store.Clean(Account));
        }

        /// <summary>Returns null for a line that can't be read, so one bad line can't lose the rest.</summary>
        public static Session Parse(string line)
        {
            string[] p = line.Split('\t');
            var s = new Session();
            if (p.Length < 8 || !DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out s.Start) || !DateTime.TryParse(p[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out s.End)
                || !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out s.Seconds) || !double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out s.Focus)) return null;
            s.Key = p[4]; s.Name = p[5]; s.Launcher = p[6]; s.Account = p[7];
            return s;
        }
    }

    /// <summary>
    /// Counts time in games without polling. Windows says when the active window changes and when a game closes,
    /// so in between this uses no processor time at all.
    /// </summary>
    class Tracker : IDisposable
    {
        public const string Done = "sessions.tsv", Open = "open.tsv";
        const double ShortestSeconds = 60;

        class Live
        {
            public Session Data;
            public Game Game;
            public double Since;          // awake time when it was last started
            public bool Running;
            public readonly Dictionary<int, ProcessWait> Programs = new Dictionary<int, ProcessWait>();
            public double Total(double now) { return Data.Seconds + (Running ? now - Since : 0); }
        }

        class ProcessWait : WaitHandle
        {
            RegisteredWaitHandle registered;
            public ProcessWait(IntPtr process, WaitOrTimerCallback ended)
            {
                SafeWaitHandle = new SafeWaitHandle(process, true);
                registered = ThreadPool.RegisterWaitForSingleObject(this, ended, null, Timeout.Infinite, true);
            }
            protected override void Dispose(bool explicitly)
            {
                if (registered != null) { registered.Unregister(null); registered = null; }
                base.Dispose(explicitly);
            }
        }

        readonly Action<Action> post;
        readonly Dictionary<string, Live> live = new Dictionary<string, Live>();
        readonly HashSet<string> notGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Native.WinEvent callback;
        readonly System.Windows.Forms.Timer saver = new System.Windows.Forms.Timer { Interval = 5 * 60 * 1000 };
        readonly System.Windows.Forms.Timer closer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer checker = new System.Windows.Forms.Timer { Interval = 20 * 1000 };
        readonly double grace;
        List<Game> games;
        DateTime gamesRead;
        Live focused;
        double focusedSince;

        /// <param name="post">Runs something on the app's main thread.</param>
        /// <param name="grace">Seconds a game may be closed and reopened and still be the same session.</param>
        public Tracker(Action<Action> post, double grace = 120)
        {
            this.post = post;
            this.grace = grace;
            callback = (hook, type, window, obj, child, thread, time) => Focused(window);
            saver.Tick += (s, e) => Save();
            closer.Tick += (s, e) => Finish(false);
            checker.Tick += (s, e) => CheckUnwatched();
        }

        public bool Playing { get { return live.Values.Any(l => l.Running); } }

        public void Start()
        {
            // Left over from a crash or power cut: keep what was counted up to then.
            foreach (string line in Store.Read(Open)) { Session s = Session.Parse(line); if (s != null && s.Seconds >= ShortestSeconds) Store.Append(Done, s.Line()); }
            Store.Update(Open, l => new string[0]);
            Reload();
            Native.SetWinEventHook(3, 3, IntPtr.Zero, callback, 0, 0, 2); // active window changed, ignoring our own
            // Games that were already open when Burrow started.
            Native.EnumWindows((w, d) => { if (Native.IsWindowVisible(w)) Look(w); return true; }, IntPtr.Zero);
            Focused(Native.GetForegroundWindow());
        }

        public void Reload() { games = Library.Discover(); gamesRead = DateTime.UtcNow; notGames.Clear(); }

        void Focused(IntPtr window)
        {
            double now = Native.AwakeSeconds();
            if (focused != null) focused.Data.Focus += now - focusedSince;
            focused = Look(window);
            focusedSince = now;
        }

        /// <summary>Returns the game a window belongs to and makes sure it's being counted.</summary>
        Live Look(IntPtr window)
        {
            int pid;
            if (window == IntPtr.Zero || Native.GetWindowThreadProcessId(window, out pid) == 0 || pid == 0) return null;
            foreach (Live l in live.Values) if (l.Running && l.Programs.ContainsKey(pid)) return l;
            string path = Native.ProcessPath(pid);
            if (path == null || notGames.Contains(path)) return null;
            Game game = Library.Match(games, path);
            if (game == null && DateTime.UtcNow - gamesRead > TimeSpan.FromMinutes(10))
            {
                // A program not seen before could be a game installed since the last look.
                Reload();
                game = Library.Match(games, path);
            }
            if (game == null) { notGames.Add(path); return null; }
            return Begin(game, pid);
        }

        Live Begin(Game game, int pid)
        {
            Live l;
            double now = Native.AwakeSeconds();
            if (!live.TryGetValue(game.Key, out l))
            {
                live[game.Key] = l = new Live { Game = game, Data = new Session { Start = DateTime.UtcNow, Key = game.Key, Name = game.Name, Launcher = game.Launcher } };
                SetAccount(l);
            }
            if (!l.Running) { l.Running = true; l.Since = now; }
            IntPtr process = Native.OpenProcess(0x100000, false, pid); // wait for it to close, nothing else
            l.Programs[pid] = process == IntPtr.Zero ? null : new ProcessWait(process, (s, timedOut) => post(() => Ended(l, pid)));
            if (process == IntPtr.Zero) checker.Start();
            saver.Start();
            Save();
            return l;
        }

        void Ended(Live l, int pid)
        {
            ProcessWait wait;
            if (!l.Programs.TryGetValue(pid, out wait)) return;
            if (wait != null) wait.Dispose();
            l.Programs.Remove(pid);
            if (l.Programs.Count > 0 || !l.Running) return;
            double now = Native.AwakeSeconds();
            if (focused == l) { l.Data.Focus += now - focusedSince; focused = null; }
            l.Data.Seconds += now - l.Since;
            l.Data.End = DateTime.UtcNow;
            l.Running = false;
            // Siege and Valorant only update the account's folder while running, so look again now.
            SetAccount(l);
            Save();
            closer.Interval = (int)(grace * 1000) + 500;
            closer.Stop();
            closer.Start();
        }

        static void SetAccount(Live l)
        {
            Account a = Library.CurrentAccount(l.Game);
            if (a == null) return;
            // Steam may already be signed out by the time the game closes. Keep who started it.
            if (l.Data.Account != "" && Library.Kind(a.Key) != "ubi" && Library.Kind(a.Key) != "riot") return;
            l.Data.Account = a.Key;
            if (!string.IsNullOrEmpty(a.Name)) Store.SetMap("account-names.tsv", a.Key, a.Name);
        }

        /// <summary>Only used if Windows won't let us wait on a game directly.</summary>
        void CheckUnwatched()
        {
            bool any = false;
            foreach (Live l in live.Values.ToList())
                foreach (int pid in l.Programs.Where(p => p.Value == null).Select(p => p.Key).ToList())
                {
                    string path = Native.ProcessPath(pid);
                    Game g = path == null ? null : Library.Match(games, path);
                    if (g == null || g.Key != l.Data.Key) Ended(l, pid); else any = true;
                }
            if (!any) checker.Stop();
        }

        /// <summary>Saves games in progress, so a crash loses five minutes at most.</summary>
        void Save()
        {
            double now = Native.AwakeSeconds();
            var lines = live.Values.Select(l => new Session
            {
                Start = l.Data.Start, End = l.Running ? DateTime.UtcNow : l.Data.End, Seconds = l.Total(now),
                Focus = l.Data.Focus + (focused == l ? now - focusedSince : 0), Key = l.Data.Key, Name = l.Data.Name, Launcher = l.Data.Launcher, Account = l.Data.Account
            }.Line()).ToList();
            try { Store.Update(Open, old => lines); }
            catch (IOException) { } // The next save will catch up.
            if (!Playing) saver.Stop();
        }

        /// <summary>Writes finished sessions to the permanent list.</summary>
        void Finish(bool everything)
        {
            closer.Stop();
            foreach (Live l in live.Values.ToList())
            {
                if (l.Running && !everything) continue;
                if (l.Running)
                {
                    double now = Native.AwakeSeconds();
                    l.Data.Seconds += now - l.Since;
                    if (focused == l) l.Data.Focus += now - focusedSince;
                    l.Data.End = DateTime.UtcNow;
                }
                else if (!everything && (DateTime.UtcNow - l.Data.End).TotalSeconds < grace) { closer.Start(); continue; }
                foreach (ProcessWait w in l.Programs.Values) if (w != null) w.Dispose();
                if (l.Data.Seconds >= ShortestSeconds) Store.Append(Done, l.Data.Line());
                live.Remove(l.Data.Key);
            }
            Save();
        }

        public void Dispose()
        {
            Finish(true);
            saver.Dispose();
            closer.Dispose();
            checker.Dispose();
        }
    }
}
