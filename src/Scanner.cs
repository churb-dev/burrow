using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Burrow
{
    enum Kind { Games, Video, Pictures, Audio, Documents, Archives, Apps, Other }

    class Node
    {
        public string Name;
        public long Size;
        public Kind Kind;
        public bool Folder;
        public Node Parent;
        public List<Node> Kids;
        /// <summary>Space taken by things too small to show on their own.</summary>
        public long Rest;
        // Only used while scanning.
        public long[] Kinds;

        public string FullPath
        {
            get { return Parent == null ? Name : Parent.Parent == null ? Parent.Name + Name : Parent.FullPath + "\\" + Name; }
        }
    }

    /// <summary>Measures a drive. Only runs when asked, and steps aside for anything else that needs the disk.</summary>
    class Scanner
    {
        const long ShowFrom = 1 << 20;
        const int MaxKids = 60;
        static readonly Dictionary<string, Kind> Types = Extensions();

        class Job { public Node Node; public string Path; public int Zone; } // Zone: a Kind that everything inside has, or -1.

        readonly Stack<Job> jobs = new Stack<Job>();
        readonly Dictionary<string, Kind> zones = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase);
        int busy, files;
        volatile bool stop;

        public readonly Node Root;
        public long[] Kinds = new long[8];
        public DateTime Finished;
        public bool Done { get; private set; }
        public int Files { get { return files; } }

        public Scanner(string drive, IEnumerable<string> gameFolders)
        {
            Root = new Node { Name = drive, Folder = true };
            foreach (string folder in gameFolders) zones[folder] = Kind.Games;
            zones[Environment.GetFolderPath(Environment.SpecialFolder.Windows)] = Kind.Other;
            foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }) zones[Environment.GetFolderPath(f)] = Kind.Apps;
        }

        public void Stop() { stop = true; }

        /// <param name="gentle">True while a game is running: fewer threads, and only disk time nobody else wants.</param>
        public void Run(bool gentle)
        {
            jobs.Push(new Job { Node = Root, Path = Root.Name, Zone = -1 });
            var threads = new List<Thread>();
            for (int i = 0; i < (gentle ? 1 : Math.Max(1, Math.Min(Environment.ProcessorCount / 2, 4))); i++)
            {
                var t = new Thread(() => Work(gentle)) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
                t.Start();
                threads.Add(t);
            }
            foreach (Thread t in threads) t.Join();
            if (stop) return;
            AddHidden();
            Settle(Root);
            Kinds = Root.Kinds;
            Finished = DateTime.UtcNow;
            Done = true;
            try { Save(); } catch (IOException) { } // It only means the next open has to scan again.
        }

        void Work(bool gentle)
        {
            if (gentle) Native.SetThreadPriority(Native.GetCurrentThread(), 0x10000); // background mode: lowest CPU and disk priority
            while (true)
            {
                Job job;
                lock (jobs)
                {
                    while (jobs.Count == 0 && busy > 0 && !stop) Monitor.Wait(jobs);
                    if (jobs.Count == 0 || stop) { Monitor.PulseAll(jobs); return; }
                    job = jobs.Pop();
                    busy++;
                }
                List<Job> found = null;
                try { found = Read(job); }
                finally
                {
                    lock (jobs)
                    {
                        if (found != null) foreach (Job j in found) jobs.Push(j);
                        busy--;
                        Monitor.PulseAll(jobs);
                    }
                }
            }
        }

        unsafe List<Job> Read(Job job)
        {
            Node folder = job.Node;
            var kinds = new long[8];
            folder.Kinds = kinds;
            var found = new List<Job>();
            var kids = new List<Node>();
            long total = 0, rest = 0;
            int count = 0;
            FindData d;
            string slash = job.Path.EndsWith("\\") ? job.Path : job.Path + "\\";
            IntPtr h = FindFirstFileEx(@"\\?\" + slash + "*", 1, out d, 0, IntPtr.Zero, 2); // no short names, big batches
            if (h == new IntPtr(-1)) return found; // Windows keeps some folders private.
            try
            {
                do
                {
                    if (d.Name[0] == '.' && (d.Name[1] == 0 || (d.Name[1] == '.' && d.Name[2] == 0))) continue;
                    if ((d.Attributes & 0x10) != 0)
                    {
                        string name = new string(d.Name);
                        // Links to other folders would be counted twice. OneDrive folders are also "links", but real.
                        if ((d.Attributes & 0x400) != 0 && (d.Tag == 0xA0000003 || d.Tag == 0xA000000C)) continue;
                        string path = slash + name;
                        int zone = job.Zone;
                        Kind z;
                        if (zones.TryGetValue(path, out z)) zone = (int)z;
                        else if (zone < 0 && name.Equals("AppData", StringComparison.OrdinalIgnoreCase)) zone = (int)Kind.Apps;
                        else if (zone < 0 && name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) zone = (int)Kind.Other;
                        var kid = new Node { Name = name, Folder = true, Kind = Kind.Other, Parent = folder };
                        kids.Add(kid);
                        found.Add(new Job { Node = kid, Path = path, Zone = zone });
                        continue;
                    }
                    count++;
                    long size = ((long)d.SizeHigh << 32) | d.SizeLow;
                    if ((d.Attributes & 0x401000) != 0) size = 0; // only in the cloud, not on this drive
                    else if ((d.Attributes & 0xA00) != 0) size = OnDisk(slash + new string(d.Name), size); // compressed or sparse
                    Kind kind;
                    if (job.Zone >= 0) kind = (Kind)job.Zone;
                    else if (!Types.TryGetValue(Extension(d.Name), out kind)) kind = Kind.Other;
                    kinds[(int)kind] += size;
                    total += size;
                    if (size >= ShowFrom) kids.Add(new Node { Name = new string(d.Name), Size = size, Kind = kind, Parent = folder }); else rest += size;
                }
                while (!stop && FindNextFile(h, out d));
            }
            finally { FindClose(h); }
            folder.Rest = rest;
            folder.Kids = kids;
            Interlocked.Add(ref files, count);
            for (Node n = folder; n != null; n = n.Parent) Interlocked.Add(ref n.Size, total);
            return found;
        }

        static long OnDisk(string path, long size)
        {
            uint high, low = GetCompressedFileSize(@"\\?\" + path, out high);
            return low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0 ? size : ((long)high << 32) | low;
        }

        /// <summary>Adds what Windows says is used but won't show, such as restore points and other people's files.</summary>
        void AddHidden()
        {
            var info = new DriveInfo(Root.Name);
            long missing = info.TotalSize - info.TotalFreeSpace - Root.Size;
            if (missing < 1L << 28 || Root.Kids == null) return;
            Root.Kids = new List<Node>(Root.Kids) { new Node { Name = "Hidden by Windows", Size = missing, Kind = Kind.Other, Parent = Root } };
            Root.Kinds[(int)Kind.Other] += missing;
            Root.Size += missing;
        }

        /// <summary>Adds up each folder's kinds, and folds away what's too small to see.</summary>
        static void Settle(Node n)
        {
            if (n.Kinds == null) n.Kinds = new long[8];
            var kids = n.Kids == null ? new List<Node>() : n.Kids;
            foreach (Node k in kids)
                if (k.Folder)
                {
                    Settle(k);
                    for (int i = 0; i < 8; i++) n.Kinds[i] += k.Kinds[i];
                    k.Kinds = null;
                }
            n.Kind = (Kind)Array.IndexOf(n.Kinds, n.Kinds.Max());
            var keep = kids.Where(k => k.Size >= ShowFrom).OrderByDescending(k => k.Size).Take(MaxKids).ToList();
            n.Rest = n.Size - keep.Sum(k => k.Size);
            n.Kids = keep;
        }

        // ---- remembering the last scan ----

        static string CacheFile(string drive) { return Store.At("map-" + drive[0] + ".bin"); }

        void Save()
        {
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(new DeflateStream(ms, CompressionMode.Compress), Encoding.UTF8))
                {
                    w.Write(2);
                    w.Write(Finished.Ticks);
                    w.Write(files);
                    foreach (long k in Kinds) w.Write(k);
                    Write(w, Root);
                }
                Directory.CreateDirectory(Store.Dir);
                Store.Replace(CacheFile(Root.Name), ms.ToArray());
            }
        }

        static void Write(BinaryWriter w, Node n)
        {
            w.Write(n.Name); w.Write(n.Size); w.Write(n.Rest); w.Write((byte)n.Kind); w.Write(n.Folder);
            w.Write(n.Kids == null ? 0 : n.Kids.Count);
            if (n.Kids != null) foreach (Node k in n.Kids) Write(w, k);
        }

        static Node Read(BinaryReader r, Node parent)
        {
            var n = new Node { Name = r.ReadString(), Size = r.ReadInt64(), Rest = r.ReadInt64(), Kind = (Kind)r.ReadByte(), Folder = r.ReadBoolean(), Parent = parent };
            int count = r.ReadInt32();
            n.Kids = new List<Node>(count);
            for (int i = 0; i < count; i++) n.Kids.Add(Read(r, n));
            return n;
        }

        Scanner(Node root) { Root = root; Done = true; }

        /// <summary>Returns the last finished scan of a drive, or null.</summary>
        public static Scanner Load(string drive)
        {
            string file = CacheFile(drive);
            if (!File.Exists(file)) return null;
            try
            {
                using (var r = new BinaryReader(new DeflateStream(File.OpenRead(file), CompressionMode.Decompress), Encoding.UTF8))
                {
                    if (r.ReadInt32() != 2) return null;
                    var when = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
                    int files = r.ReadInt32();
                    var kinds = new long[8];
                    for (int i = 0; i < 8; i++) kinds[i] = r.ReadInt64();
                    return new Scanner(Read(r, null)) { Finished = when, files = files, Kinds = kinds };
                }
            }
            catch (IOException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (ArgumentException) { return null; }
        }

        /// <summary>Reads the ending straight from Windows' buffer, so millions of file names don't each become a string.</summary>
        static unsafe string Extension(char* name)
        {
            char* dot = null;
            for (; *name != 0; name++) if (*name == '.') dot = name;
            return dot == null ? "" : new string(dot + 1);
        }

        static Dictionary<string, Kind> Extensions()
        {
            var map = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase);
            Action<Kind, string> add = (kind, list) => { foreach (string e in list.Split(' ')) map[e] = kind; };
            add(Kind.Video, "mp4 mkv mov avi wmv webm m4v flv mpg mpeg ts m2ts mts mxf 3gp vob braw r3d");
            add(Kind.Pictures, "jpg jpeg png gif bmp webp tif tiff heic heif avif svg ico psd psb ai raw cr2 cr3 nef arw dng exr hdr tga dds kra xcf");
            add(Kind.Audio, "mp3 wav flac m4a aac ogg opus wma aif aiff mid midi flp als");
            add(Kind.Documents, "pdf doc docx xls xlsx ppt pptx txt rtf odt ods odp csv md epub mobi one aep aepx prproj drp blend uproject uasset umap fbx obj stl json xml html css js cs cpp h py lua rbxl rbxlx");
            add(Kind.Archives, "zip rar 7z tar gz tgz bz2 xz zst iso img vhd vhdx cab jar");
            add(Kind.Apps, "exe dll msi msix appx apk lib pdb so bin");
            return map;
        }

        // ---- Windows ----

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        unsafe struct FindData
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint SizeHigh, SizeLow, Tag, Reserved;
            public fixed char Name[260];
            public fixed char Short[14];
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileEx(string name, int level, out FindData data, int search, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextFile(IntPtr find, out FindData data);
        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr find);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSize(string name, out uint high);
    }
}
