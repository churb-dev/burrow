using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace Burrow
{
    /// <summary>Checks the parts that don't need a screen. Run with test.ps1.</summary>
    static class Tests
    {
        static readonly List<string> log = new List<string>();
        static int failed;

        static void Check(string what, bool ok) { if (!ok) failed++; log.Add((ok ? "ok    " : "FAIL  ") + what); }

        [STAThread]
        static int Main(string[] args)
        {
            try { All(); } catch (Exception e) { failed++; log.Add("FAIL  " + e); }
            File.WriteAllLines(args[0], log);
            return failed;
        }

        static void All()
        {
            var v = Vdf.Parse("\"A\"\n{\n \"path\" \"D:\\\\Games\\\\Steam\" \"x\" { \"Playtime\" \"90\" } \"q\" \"say \\\"hi\\\" {}\" }");
            var a = Vdf.Blocks(v).First();
            Check("Steam format: paths, quotes and nesting", Vdf.Text(a, "PATH") == @"D:\Games\Steam" && Vdf.Text(a, "q") == "say \"hi\" {}" && Vdf.Text(Vdf.Blocks(a).First(), "playtime") == "90");
            Check("Steam format: cut-off file doesn't crash", Vdf.Parse("\"A\" { \"b\" \"c").Count == 1);
            Check("JSON: escapes and numbers", Library.Json("{\"Other\":1,\"DisplayName\":\"A \\\"B\\\" \\u00e9 C:\\\\x\",\"UserId\":12345}", "DisplayName") == "A \"B\" \u00e9 C:\\x" && Library.Json("{\"UserId\":12345}", "UserId") == "12345");

            foreach (string s in new[] { "Tr0ub4dor&3x", "xK9#mP2$vL", "Summer2026!" }) Check("password left out: " + s, Vault.LooksSecret(s));
            foreach (string s in new[] { "https://example.com/Watch?v=Ab3", "someone.Name1@example.com", "Hello there, 2 of you!", "IMG_2026-12-19.PNG", @"C:\Users\Me\File1.txt", "List<string>(5)", "Deep+", "gg", "RainbowSix", "#FF8C00", "1,075,755" }) Check("normal copy kept: " + s, !Vault.LooksSecret(s));

            var sizes = new List<long> { 600, 300, 60, 30, 9, 1 };
            Rectangle area = new Rectangle(10, 20, 460, 380);
            Rectangle[] boxes = StorageOverlay.Squares(sizes, area);
            Check("map: blocks stay inside", boxes.All(b => b.X >= area.X && b.Y >= area.Y && b.Right <= area.Right && b.Bottom <= area.Bottom));
            Check("map: blocks don't overlap", !boxes.Any(x => boxes.Any(y => x != y && Rectangle.Intersect(x, y).Width > 0 && Rectangle.Intersect(x, y).Height > 0)));
            Check("map: area matches size", boxes.Select((b, i) => Math.Abs(b.Width * (double)b.Height / (area.Width * area.Height) - sizes[i] / 1000.0)).All(d => d < .01));

            DateTime midnight = DateTime.Today;
            var late = new Session { Start = midnight.AddHours(-1).ToUniversalTime(), End = midnight.AddHours(3).ToUniversalTime(), Seconds = 4 * 3600, Key = "k", Name = "n", Launcher = "l" };
            double[] days = Hours.Days(new[] { late }, 7);
            Check("hours: a session past midnight is shared", Math.Abs(days[5] - 3600) < 1 && Math.Abs(days[6] - 3 * 3600) < 1);
            Check("hours: old sessions are ignored", Hours.Days(new[] { new Session { Start = DateTime.UtcNow.AddDays(-60), End = DateTime.UtcNow.AddDays(-60).AddHours(1), Seconds = 3600 } }, 7).Sum() == 0);
            Session back = Session.Parse(late.Line());
            Check("session survives saving", back != null && back.Start == late.Start && back.Seconds == late.Seconds && back.Name == "n");
            Check("damaged session line is skipped", Session.Parse("2026-12-") == null && Session.Parse("a\tb\tc\td\te\tf\tg\th") == null);

            // A folder with known contents.
            string dir = Path.Combine(Store.Dir, "scan");
            Directory.CreateDirectory(dir + @"\deep\er");
            Directory.CreateDirectory(dir + @"\games\Thing");
            File.WriteAllBytes(dir + @"\clip.mp4", new byte[3 << 20]);
            File.WriteAllBytes(dir + @"\deep\er\song.mp3", new byte[2 << 20]);
            File.WriteAllBytes(dir + @"\deep\note.txt", new byte[1000]);
            File.WriteAllBytes(dir + @"\games\Thing\movie.mp4", new byte[4 << 20]);
            var scan = new Scanner(dir, new[] { dir + @"\games\Thing" });
            scan.Run(false);
            Check("scan: counts every file", scan.Files == 4);
            Check("scan: sorts into kinds", scan.Kinds[(int)Kind.Video] == 3 << 20 && scan.Kinds[(int)Kind.Audio] == 2 << 20 && scan.Kinds[(int)Kind.Documents] == 1000 && scan.Kinds[(int)Kind.Games] == 4 << 20);
            Node deep = scan.Root.Kids.First(k => k.Name == "deep");
            Check("scan: folder sizes and small leftovers", deep.Size == (2 << 20) + 1000 && deep.Rest == 1000 && deep.Kind == Kind.Audio);

            // An Epic game, and an add-on that must not show up as a game.
            string epic = Environment.GetEnvironmentVariable("BURROW_TEST_EPIC"), game = Path.Combine(Store.Dir, "Epic Game");
            Directory.CreateDirectory(epic);
            Directory.CreateDirectory(game);
            string json = "{\"LaunchExecutable\":\"Binaries/Game.exe\",\"DisplayName\":\"Epic Game\",\"InstallLocation\":\"" + game.Replace("\\", "\\\\") + "\",\"AppName\":\"Sugar\",\"CatalogNamespace\":\"ns\",\"CatalogItemId\":\"item\",\"MainGameAppName\":\"Sugar\"}";
            File.WriteAllText(epic + @"\1.item", json);
            File.WriteAllText(epic + @"\2.item", json.Replace("\"AppName\":\"Sugar\"", "\"AppName\":\"Dlc\"").Replace("\"Epic Game\"", "\"Epic Add-on\""));
            List<Game> found = Library.Discover().Where(g => g.Launcher == "Epic Games").ToList();
            Check("Epic: finds the game, not the add-on", found.Count == 1 && found[0].Launch == "com.epicgames.launcher://apps/ns%3Aitem%3ASugar?action=launch&silent=true");
            Check("match: program inside the game's folder", Library.Match(found, game + @"\Binaries\Game.exe") == found[0] && Library.Match(found, game + @" 2\Game.exe") == null && Library.Match(found, game + @"\CrashReporter.exe") == null);
            var league = new List<Game> { new Game { Key = "riot:league_of_legends.live", Name = "League", Folder = @"C:\Riot Games\League of Legends" } };
            Check("match: League client doesn't count, a match does", Library.Match(league, @"C:\Riot Games\League of Legends\LeagueClientUx.exe") == null && Library.Match(league, @"C:\Riot Games\League of Legends\Game\League of Legends.exe") != null);

            Check("sizes read well", Theme.Size(1023L << 30) == "1 TB" && Theme.Size(27L << 20) == "27 MB" && Theme.Hours(5400) == "1h 30m" && Theme.Hours(59) == "1m");
        }
    }
}
