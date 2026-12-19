using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Burrow
{
    /// <summary>Small text files in the user's own AppData. Everything stays on this PC.</summary>
    static class Store
    {
        // The override is only for tests, so they never touch real data.
        static readonly string Override = Environment.GetEnvironmentVariable("BURROW_DATA");
        public static readonly string Dir = Override ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Burrow");
        /// <summary>Keeps a test copy separate from the real one.</summary>
        public static readonly string Tag = Override == null ? "" : " test";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static string At(string name) { return Path.Combine(Dir, name); }

        /// <summary>The background app and the windows are separate programs, so they take turns with the files.</summary>
        static void Locked(Action work)
        {
            using (var m = new Mutex(false, "BurrowStore" + Tag))
            {
                bool got;
                try { got = m.WaitOne(5000); }
                catch (AbandonedMutexException) { got = true; }
                if (!got) throw new IOException("Burrow's files are busy.");
                try { Directory.CreateDirectory(Dir); work(); }
                finally { m.ReleaseMutex(); }
            }
        }

        public static string[] Read(string name)
        {
            string[] lines = new string[0];
            Locked(() => { if (File.Exists(At(name))) lines = File.ReadAllLines(At(name), Utf8); });
            return lines;
        }

        public static void Append(string name, string line)
        {
            Locked(() => File.AppendAllText(At(name), line + "\r\n", Utf8));
        }

        public static void Update(string name, Func<List<string>, IEnumerable<string>> change)
        {
            Locked(() =>
            {
                string file = At(name);
                var lines = File.Exists(file) ? File.ReadAllLines(file, Utf8).ToList() : new List<string>();
                Replace(file, Utf8.GetBytes(string.Concat(change(lines).Select(l => l + "\r\n"))));
            });
        }

        /// <summary>Writes a new file and swaps it in, so a crash or power cut can't leave half a file.</summary>
        public static void Replace(string file, byte[] data)
        {
            string fresh = file + ".new";
            File.WriteAllBytes(fresh, data);
            if (File.Exists(file)) File.Replace(fresh, file, null);
            else File.Move(fresh, file);
        }

        public static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim(); }

        /// <summary>Reads a "key, value" file.</summary>
        public static Dictionary<string, string> Map(string name)
        {
            var map = new Dictionary<string, string>();
            foreach (string line in Read(name))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) map[line.Substring(0, tab)] = line.Substring(tab + 1);
            }
            return map;
        }

        /// <summary>Sets one entry of a "key, value" file. A null value removes it.</summary>
        public static void SetMap(string name, string key, string value)
        {
            Update(name, lines =>
            {
                lines.RemoveAll(l => l.StartsWith(key + "\t", StringComparison.Ordinal));
                if (value != null) lines.Add(key + "\t" + Clean(value));
                return lines;
            });
        }

        public static string Setting(string key, string fallback)
        {
            string v;
            return Map("settings.tsv").TryGetValue(key, out v) ? v : fallback;
        }

        public static void SetSetting(string key, string value) { SetMap("settings.tsv", key, value); }
    }
}
