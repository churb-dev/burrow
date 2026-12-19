using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Burrow
{
    class Game
    {
        public string Key, Name, Launcher, Folder;
        /// <summary>What to open to start it: a launcher link or a program.</summary>
        public string Launch, Args;
        public string IconFile;
        public bool Installed = true;
    }

    class Account
    {
        public string Key, Name;
        public DateTime LastUsed;
    }

    class SteamTime { public string AppId, Account; public double Seconds; public DateTime Last; }

    /// <summary>Finds installed games and who is signed in, using only what launchers already leave on disk. Never reads passwords or login tokens.</summary>
    static class Library
    {
        // Tools that Steam lists like games: redistributables, Wallpaper Engine, SteamVR, Blender and similar.
        static readonly HashSet<string> NotGames = new HashSet<string> { "228980", "431960", "250820", "365670", "1070560", "1391110", "1628350", "1493710", "993090", "1905180" };
        static readonly Dictionary<string, string> RiotNames = new Dictionary<string, string>
        {
            { "valorant", "VALORANT" }, { "league_of_legends", "League of Legends" }, { "teamfighttactics", "Teamfight Tactics" },
            { "bacon", "Legends of Runeterra" }, { "lion", "2XKO" }
        };
        static readonly Regex AccountId = new Regex(@"^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", RegexOptions.IgnoreCase);

        static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        public static List<Game> Discover()
        {
            var games = new List<Game>();
            foreach (Func<IEnumerable<Game>> source in new Func<IEnumerable<Game>>[] { Custom, Steam, Epic, EpicNew, Ubisoft, Riot, Gog, Roblox, Xbox, Ea, Blizzard, Minecraft })
                // One launcher with an odd file must not hide the games of all the others.
                Try(() => { foreach (Game g in source()) if (!games.Any(x => x.Key == g.Key || Same(x.Folder, g.Folder))) games.Add(g); });
            foreach (Game g in games) g.Name = g.Name.Replace("\u00AE", "").Replace("\u2122", "").Trim();
            return games;
        }

        static void Try(Action work)
        {
            try { work(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (FormatException) { }
            catch (ArgumentException) { }
        }

        static bool Same(string a, string b) { return a != null && b != null && Norm(a).Equals(Norm(b), StringComparison.OrdinalIgnoreCase); }
        static string Norm(string path) { return path.Replace('/', '\\').TrimEnd('\\'); }

        // ---- launchers ----

        static IEnumerable<Game> Custom()
        {
            foreach (var pair in Store.Map("custom.tsv"))
                yield return new Game { Key = "own:" + pair.Key.ToLowerInvariant(), Name = pair.Value, Launcher = "Added by you", Folder = pair.Key, Launch = pair.Key, IconFile = pair.Key, Installed = File.Exists(pair.Key) };
        }

        static string SteamPath
        {
            get
            {
                string p = Reg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
                return p == null || !Directory.Exists(p) ? null : Norm(p);
            }
        }

        static IEnumerable<Game> Steam()
        {
            string steam = SteamPath;
            if (steam == null) yield break;
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
            string list = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            if (File.Exists(list))
                foreach (var lib in Vdf.Blocks(Vdf.Parse(ReadShared(list))).SelectMany(Vdf.Blocks))
                    if (Vdf.Text(lib, "path") != null) libraries.Add(Norm(Vdf.Text(lib, "path")));
            foreach (string lib in libraries)
            {
                string apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (string file in Directory.GetFiles(apps, "appmanifest_*.acf"))
                {
                    var state = Vdf.Blocks(Vdf.Parse(ReadShared(file))).FirstOrDefault();
                    if (state == null) continue;
                    string id = Vdf.Text(state, "appid"), name = Vdf.Text(state, "name"), dir = Vdf.Text(state, "installdir");
                    if (id == null || name == null || dir == null || !IsGame(id, name)) continue;
                    string folder = Path.Combine(apps, "common", dir);
                    if (!Directory.Exists(folder)) continue;
                    yield return new Game { Key = "steam:" + id, Name = name, Launcher = "Steam", Folder = folder, Launch = "steam://rungameid/" + id, IconFile = MainExe(folder) };
                }
            }
        }

        static bool IsGame(string id, string name)
        {
            return !NotGames.Contains(id) && !name.StartsWith("Proton ", StringComparison.Ordinal) && !name.StartsWith("Steam Linux Runtime", StringComparison.Ordinal);
        }

        static IEnumerable<Game> Epic()
        {
            // The override lets tests supply sample files.
            string folder = Environment.GetEnvironmentVariable("BURROW_TEST_EPIC") ?? Path.Combine(ProgramData, @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(folder)) yield break;
            foreach (string file in Directory.GetFiles(folder, "*.item"))
            {
                string json = ReadShared(file);
                string app = Json(json, "AppName"), name = Json(json, "DisplayName"), dir = Json(json, "InstallLocation"), exe = Json(json, "LaunchExecutable");
                if (string.IsNullOrEmpty(exe) || name == null || dir == null || !Directory.Exists(dir)) continue;
                // Add-ons name the game they belong to.
                string main = Json(json, "MainGameAppName");
                if (!string.IsNullOrEmpty(main) && main != app) continue;
                string id = Uri.EscapeDataString(Json(json, "CatalogNamespace") + ":" + Json(json, "CatalogItemId") + ":" + app);
                yield return new Game { Key = "epic:" + app, Name = name, Launcher = "Epic Games", Folder = Norm(dir), Launch = "com.epicgames.launcher://apps/" + id + "?action=launch&silent=true", IconFile = Path.Combine(Norm(dir), Norm(exe)) };
            }
        }

        /// <summary>Epic's newer launcher no longer writes those files, but lists its games with Windows so they can be uninstalled.</summary>
        static IEnumerable<Game> EpicNew()
        {
            const string list = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            foreach (var entry in SubKeys(list).Concat(SubKeys(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")).Concat(SubKeys(list, Registry.CurrentUser)))
            {
                string dir = entry.Value("InstallLocation"), name = entry.Value("DisplayName");
                Match m = Regex.Match(entry.Value("UninstallString") ?? "", @"com\.epicgames\.launcher://apps/([^?""]+)\?action=uninstall");
                if (!m.Success || name == null || string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                string id = Uri.UnescapeDataString(m.Groups[1].Value), app = id.Substring(id.LastIndexOf(':') + 1);
                if (app.StartsWith("UE_", StringComparison.Ordinal)) continue; // Unreal Engine itself
                yield return new Game { Key = "epic:" + app, Name = name, Launcher = "Epic Games", Folder = Norm(dir), Launch = "com.epicgames.launcher://apps/" + Uri.EscapeDataString(id) + "?action=launch&silent=true", IconFile = MainExe(dir) };
            }
        }

        static IEnumerable<Game> Ubisoft()
        {
            foreach (var entry in SubKeys(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs"))
            {
                string dir = entry.Value("InstallDir");
                if (dir == null || !Directory.Exists(dir)) continue;
                dir = Norm(dir);
                yield return new Game { Key = "ubi:" + entry.Name, Name = Path.GetFileName(dir), Launcher = "Ubisoft Connect", Folder = dir, Launch = "uplay://launch/" + entry.Name + "/0", IconFile = MainExe(dir) };
            }
        }

        static IEnumerable<Game> Riot()
        {
            string meta = Path.Combine(ProgramData, @"Riot Games\Metadata");
            string installs = Path.Combine(ProgramData, @"Riot Games\RiotClientInstalls.json");
            if (!Directory.Exists(meta) || !File.Exists(installs)) yield break;
            string client = Json(ReadShared(installs), "rc_default") ?? Json(ReadShared(installs), "rc_live");
            foreach (string file in Directory.GetFiles(meta, "*.product_settings.yaml", SearchOption.AllDirectories))
            {
                string[] id = Path.GetFileName(file).Split('.');
                string name;
                if (!RiotNames.TryGetValue(id[0], out name)) continue;
                Match m = Regex.Match(ReadShared(file), "product_install_full_path:\\s*\"([^\"]+)\"");
                if (!m.Success) continue;
                string dir = Norm(m.Groups[1].Value);
                if (!Directory.Exists(dir) || !Directory.EnumerateFiles(dir, "*.exe").Any()) continue;
                if (id[1] != "live") name += " (" + id[1].ToUpperInvariant() + ")";
                yield return new Game { Key = "riot:" + id[0] + "." + id[1], Name = name, Launcher = "Riot Games", Folder = dir, Launch = client == null ? null : Norm(client), Args = "--launch-product=" + id[0] + " --launch-patchline=" + id[1], IconFile = MainExe(dir) };
            }
        }

        static IEnumerable<Game> Gog()
        {
            foreach (var entry in SubKeys(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
            {
                string dir = entry.Value("path"), name = entry.Value("gameName"), exe = entry.Value("exe");
                if (dir == null || name == null || exe == null || !File.Exists(exe) || !string.IsNullOrEmpty(entry.Value("dependsOn"))) continue;
                yield return new Game { Key = "gog:" + entry.Name, Name = name, Launcher = "GOG", Folder = Norm(dir), Launch = exe, IconFile = exe };
            }
        }

        static IEnumerable<Game> Roblox()
        {
            string versions = Path.Combine(LocalData, @"Roblox\Versions");
            if (!Directory.Exists(versions)) yield break;
            string exe = Directory.GetDirectories(versions).Select(d => Path.Combine(d, "RobloxPlayerBeta.exe")).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (exe != null) yield return new Game { Key = "roblox", Name = "Roblox", Launcher = "Roblox", Folder = versions, Launch = exe, IconFile = exe };
        }

        static IEnumerable<Game> Xbox()
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                string root = Path.Combine(drive.Name, "XboxGames");
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.GetDirectories(root))
                {
                    string helper = Path.Combine(dir, @"Content\gamelaunchhelper.exe");
                    if (File.Exists(helper)) yield return new Game { Key = "xbox:" + Path.GetFileName(dir), Name = Path.GetFileName(dir), Launcher = "Xbox", Folder = dir, Launch = helper, IconFile = MainExe(Path.Combine(dir, "Content")) };
                }
            }
        }

        static IEnumerable<Game> Ea()
        {
            foreach (var entry in SubKeys(@"SOFTWARE\WOW6432Node\EA Games").Concat(SubKeys(@"SOFTWARE\EA Games")))
            {
                string dir = entry.Value("Install Dir"), exe = dir == null ? null : MainExe(dir);
                if (exe != null) yield return new Game { Key = "ea:" + entry.Name, Name = entry.Value("DisplayName") ?? entry.Name, Launcher = "EA", Folder = Norm(dir), Launch = exe, IconFile = exe };
            }
        }

        static IEnumerable<Game> Blizzard()
        {
            foreach (var entry in SubKeys(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"))
            {
                string publisher = entry.Value("Publisher"), dir = entry.Value("InstallLocation"), name = entry.Value("DisplayName");
                if (publisher == null || publisher.IndexOf("Blizzard", StringComparison.OrdinalIgnoreCase) < 0 || name == null || name == "Battle.net" || string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                string exe = Directory.GetFiles(dir, "*Launcher.exe").FirstOrDefault() ?? MainExe(dir);
                if (exe != null) yield return new Game { Key = "bnet:" + name, Name = name, Launcher = "Battle.net", Folder = Norm(dir), Launch = exe, IconFile = exe };
            }
        }

        static IEnumerable<Game> Minecraft()
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
            if (!Directory.Exists(data)) yield break;
            string launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Minecraft Launcher\MinecraftLauncher.exe");
            bool has = File.Exists(launcher);
            yield return new Game { Key = "minecraft", Name = "Minecraft: Java Edition", Launcher = "Minecraft", Folder = data, Launch = has ? launcher : "minecraft://", IconFile = has ? launcher : null };
        }

        /// <summary>The biggest program that isn't an installer or helper is nearly always the game.</summary>
        static string MainExe(string dir)
        {
            string exe = null;
            // Some stores lock their folders. The game still counts, it just has no icon.
            Try(() =>
            {
                // Games made with Unreal keep theirs further in.
                foreach (string at in new[] { dir, Path.Combine(dir, @"Binaries\Win64") }.Concat(Directory.Exists(dir) ? Directory.GetDirectories(dir).Select(d => Path.Combine(d, @"Binaries\Win64")) : new string[0]))
                    if (exe == null && Directory.Exists(at)) exe = new DirectoryInfo(at).GetFiles("*.exe").Where(f => !IsHelper(f.Name)).OrderByDescending(f => f.Length).Select(f => f.FullName).FirstOrDefault();
            });
            return exe;
        }

        static bool IsHelper(string exe)
        {
            string n = exe.ToLowerInvariant();
            return new[] { "unins", "setup", "redist", "crash", "launcher", "helper", "report" }.Any(n.Contains);
        }

        /// <summary>Which game a running program belongs to, if any.</summary>
        public static Game Match(List<Game> games, string exe)
        {
            string file = Path.GetFileName(exe);
            if (exe.IndexOf(@"\java-runtime-", StringComparison.OrdinalIgnoreCase) > 0 && file.StartsWith("javaw", StringComparison.OrdinalIgnoreCase))
                return games.FirstOrDefault(g => g.Key == "minecraft") ?? new Game { Key = "minecraft", Name = "Minecraft: Java Edition", Launcher = "Minecraft" };
            foreach (Game g in games)
            {
                if (g.Folder == null) continue;
                if (Kind(g.Key) == "own") { if (Same(g.Folder, exe)) return g; continue; }
                if (!exe.StartsWith(g.Folder + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                // Sitting in a launcher or the League client isn't playing.
                if (IsHelper(file) || file.StartsWith("LeagueClient", StringComparison.OrdinalIgnoreCase) || file.StartsWith("RobloxStudio", StringComparison.OrdinalIgnoreCase)) return null;
                return g;
            }
            return null;
        }

        // ---- accounts ----

        public static string Kind(string key) { int colon = key.IndexOf(':'); return colon < 0 ? key : key.Substring(0, colon); }

        /// <summary>Who is playing this game right now, or null when the launcher doesn't say.</summary>
        public static Account CurrentAccount(Game game)
        {
            Account found = null;
            Try(() => found = Current(game));
            return found;
        }

        static Account Current(Game game)
        {
            switch (Kind(game.Key))
            {
                case "steam":
                    object id = null;
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess")) if (k != null) id = k.GetValue("ActiveUser");
                    if (!(id is int) || (int)id == 0) return null;
                    string steamId = "steam:" + (uint)(int)id;
                    return SteamAccounts().FirstOrDefault(a => a.Key == steamId) ?? new Account { Key = steamId };
                case "epic":
                    string epic = Reg(Registry.CurrentUser, @"Software\Epic Games\Unreal Engine\Identifiers", "AccountId");
                    return string.IsNullOrEmpty(epic) ? null : new Account { Key = "epic:" + epic };
                case "ubi": return UbisoftAccounts(game).OrderByDescending(a => a.LastUsed).FirstOrDefault();
                case "riot": return game.Key.StartsWith("riot:valorant", StringComparison.Ordinal) ? RiotAccounts().OrderByDescending(a => a.LastUsed).FirstOrDefault() : null;
                case "roblox":
                    string file = Path.Combine(LocalData, @"Roblox\LocalStorage\appStorage.json");
                    if (!File.Exists(file)) return null;
                    string json = ReadShared(file), user = Json(json, "UserId");
                    return string.IsNullOrEmpty(user) ? null : new Account { Key = "roblox:" + user, Name = Json(json, "Username") };
                default: return null;
            }
        }

        /// <summary>Accounts this PC already knows about, so past ones can be named before they play again.</summary>
        public static List<Account> KnownAccounts(List<Game> games)
        {
            var all = new List<Account>();
            foreach (Func<IEnumerable<Account>> source in new Func<IEnumerable<Account>>[] {
                SteamAccounts, RiotAccounts, () => games.Where(g => Kind(g.Key) == "ubi").SelectMany(UbisoftAccounts),
                () => games.Where(g => g.Key == "roblox" || Kind(g.Key) == "epic").Select(CurrentAccount).Where(a => a != null) })
                Try(() => { foreach (Account a in source()) if (!all.Any(x => x.Key == a.Key)) all.Add(a); });
            return all;
        }

        static IEnumerable<Account> SteamAccounts()
        {
            string steam = SteamPath, file = steam == null ? null : Path.Combine(steam, @"config\loginusers.vdf");
            if (file == null || !File.Exists(file)) yield break;
            foreach (var users in Vdf.Blocks(Vdf.Parse(ReadShared(file))))
                foreach (var user in users)
                {
                    ulong id; long when;
                    var info = user.Value as Dictionary<string, object>;
                    if (info == null || !ulong.TryParse(user.Key, out id)) continue;
                    long.TryParse(Vdf.Text(info, "Timestamp"), out when);
                    yield return new Account { Key = "steam:" + (uint)(id & 0xFFFFFFFF), Name = Vdf.Text(info, "PersonaName"), LastUsed = Unix(when) };
                }
        }

        /// <summary>Siege and Ubisoft Connect keep a folder per account, named by its ID. The newest one is the one playing.</summary>
        static IEnumerable<Account> UbisoftAccounts(Game game)
        {
            var found = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            if (game.Name.IndexOf("Siege", StringComparison.OrdinalIgnoreCase) >= 0)
                AddFolders(found, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Rainbow Six - Siege"));
            string launcher = Reg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher", "InstallDir");
            if (found.Count == 0 && launcher != null) AddFolders(found, Path.Combine(launcher, "savegames"));
            return found.Select(f => new Account { Key = "ubi:" + f.Key.ToLowerInvariant(), LastUsed = f.Value });
        }

        static IEnumerable<Account> RiotAccounts()
        {
            var found = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            AddFolders(found, Path.Combine(LocalData, @"VALORANT\Saved\Config"));
            return found.Select(f => new Account { Key = "riot:" + f.Key.ToLowerInvariant(), LastUsed = f.Value });
        }

        static void AddFolders(Dictionary<string, DateTime> found, string root)
        {
            if (!Directory.Exists(root)) return;
            foreach (DirectoryInfo d in new DirectoryInfo(root).GetDirectories())
            {
                Match m = AccountId.Match(d.Name);
                if (!m.Success) continue;
                DateTime when = DateTime.MinValue, before;
                foreach (FileInfo f in d.GetFiles("*", SearchOption.AllDirectories)) if (f.LastWriteTimeUtc > when) when = f.LastWriteTimeUtc;
                if (!found.TryGetValue(m.Value, out before) || when > before) found[m.Value] = when;
            }
        }

        // ---- hours Steam already recorded ----

        public static List<SteamTime> SteamTimes()
        {
            var times = new List<SteamTime>();
            string users = SteamPath == null ? null : Path.Combine(SteamPath, "userdata");
            if (users == null || !Directory.Exists(users)) return times;
            foreach (string user in Directory.GetDirectories(users))
                Try(() =>
                {
                    string file = Path.Combine(user, @"config\localconfig.vdf");
                    if (!File.Exists(file)) return;
                    var at = Vdf.Blocks(Vdf.Parse(ReadShared(file))).FirstOrDefault();
                    foreach (string step in new[] { "Software", "Valve", "Steam", "apps" })
                    {
                        object next;
                        if (at == null || !at.TryGetValue(step, out next)) return;
                        at = next as Dictionary<string, object>;
                    }
                    if (at == null) return;
                    foreach (var app in at)
                    {
                        double minutes; long last;
                        var info = app.Value as Dictionary<string, object>;
                        if (info == null || NotGames.Contains(app.Key) || !double.TryParse(Vdf.Text(info, "Playtime"), out minutes) || minutes <= 0) continue;
                        long.TryParse(Vdf.Text(info, "LastPlayed"), out last);
                        times.Add(new SteamTime { AppId = app.Key, Account = "steam:" + Path.GetFileName(user), Seconds = minutes * 60, Last = Unix(last) });
                    }
                });
            return times;
        }

        public static string SteamName(string id)
        {
            string name;
            return AddedToSteam().TryGetValue(id, out name) ? name : Reg(Registry.CurrentUser, @"Software\Valve\Steam\Apps\" + id, "Name");
        }

        static Dictionary<string, string> added;

        /// <summary>Programs people add to Steam themselves get a negative number, and their names are kept in a separate file.</summary>
        static Dictionary<string, string> AddedToSteam()
        {
            if (added != null) return added;
            added = new Dictionary<string, string>();
            Try(() =>
            {
                string users = SteamPath == null ? null : Path.Combine(SteamPath, "userdata");
                if (users == null || !Directory.Exists(users)) return;
                Encoding raw = Encoding.GetEncoding(28591); // one character per byte
                foreach (string file in Directory.GetDirectories(users).Select(u => Path.Combine(u, @"config\shortcuts.vdf")).Where(File.Exists))
                    foreach (Match m in Regex.Matches(raw.GetString(File.ReadAllBytes(file)), @"\x02appid\x00(.{4})\x01AppName\x00([^\x00]+)\x00", RegexOptions.Singleline | RegexOptions.IgnoreCase))
                        added[BitConverter.ToInt32(raw.GetBytes(m.Groups[1].Value), 0).ToString()] = Encoding.UTF8.GetString(raw.GetBytes(m.Groups[2].Value));
            });
            return added;
        }

        /// <summary>Steam keeps cover art on disk for games in the library.</summary>
        public static string SteamArt(string key, params string[] names)
        {
            string found = null;
            if (Kind(key) == "steam" && SteamPath != null)
                Try(() =>
                {
                    string dir = Path.Combine(SteamPath, @"appcache\librarycache", key.Substring(6));
                    if (Directory.Exists(dir)) found = names.SelectMany(n => Directory.GetFiles(dir, n, SearchOption.AllDirectories)).FirstOrDefault();
                });
            return found;
        }

        // ---- helpers ----

        static DateTime Unix(long seconds) { return seconds <= 0 ? DateTime.MinValue : new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds); }

        static string ReadShared(string file)
        {
            using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
        }

        static string Reg(RegistryKey root, string key, string name)
        {
            using (RegistryKey k = root.OpenSubKey(key)) return k == null ? null : k.GetValue(name) as string;
        }

        class Entry
        {
            public string Name;
            public Dictionary<string, string> Values;
            public string Value(string name) { string v; return Values.TryGetValue(name, out v) ? v : null; }
        }

        static IEnumerable<Entry> SubKeys(string path, RegistryKey root = null)
        {
            using (RegistryKey k = (root ?? Registry.LocalMachine).OpenSubKey(path))
            {
                if (k == null) yield break;
                foreach (string name in k.GetSubKeyNames())
                    using (RegistryKey sub = k.OpenSubKey(name))
                        if (sub != null)
                            yield return new Entry { Name = name, Values = sub.GetValueNames().Where(n => sub.GetValue(n) is string).ToDictionary(n => n, n => (string)sub.GetValue(n), StringComparer.OrdinalIgnoreCase) };
            }
        }

        /// <summary>Reads one field from a JSON file without loading a JSON library into the background app.</summary>
        public static string Json(string json, string field)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(field) + "\"\\s*:\\s*(?:\"((?:\\\\.|[^\"\\\\])*)\"|(\\d+))");
            if (!m.Success) return null;
            if (m.Groups[2].Success) return m.Groups[2].Value;
            return Regex.Replace(m.Groups[1].Value, @"\\(?:u([0-9a-fA-F]{4})|(.))", e =>
                e.Groups[1].Success ? ((char)Convert.ToInt32(e.Groups[1].Value, 16)).ToString() : e.Groups[2].Value == "n" ? "\n" : e.Groups[2].Value == "t" ? "\t" : e.Groups[2].Value);
        }
    }

    /// <summary>Steam's own text format: "key" "value" and "key" { ... }.</summary>
    static class Vdf
    {
        public static Dictionary<string, object> Parse(string text) { int at = 0; return Block(text, ref at); }

        public static string Text(Dictionary<string, object> d, string key) { object v; return d.TryGetValue(key, out v) ? v as string : null; }

        public static IEnumerable<Dictionary<string, object>> Blocks(Dictionary<string, object> d) { return d.Values.OfType<Dictionary<string, object>>(); }

        static Dictionary<string, object> Block(string s, ref int at)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                bool bracket;
                string key = Token(s, ref at, out bracket);
                if (key == null || bracket) return d;
                string value = Token(s, ref at, out bracket);
                if (value == null || (bracket && value == "}")) return d;
                d[key] = bracket ? (object)Block(s, ref at) : value;
            }
        }

        static string Token(string s, ref int at, out bool bracket)
        {
            bracket = false;
            while (at < s.Length && (char.IsWhiteSpace(s[at]) || s[at] == '\uFEFF')) at++;
            if (at >= s.Length) return null;
            if (s[at] == '{' || s[at] == '}') { bracket = true; return s[at++].ToString(); }
            var b = new StringBuilder();
            if (s[at] != '"')
            {
                while (at < s.Length && !char.IsWhiteSpace(s[at]) && s[at] != '{' && s[at] != '}') b.Append(s[at++]);
                return b.ToString();
            }
            for (at++; at < s.Length && s[at] != '"'; at++)
            {
                if (s[at] == '\\' && at + 1 < s.Length) { at++; b.Append(s[at] == 'n' ? '\n' : s[at] == 't' ? '\t' : s[at]); }
                else b.Append(s[at]);
            }
            at++;
            return b.ToString();
        }
    }
}
