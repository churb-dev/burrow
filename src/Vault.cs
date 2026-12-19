using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Burrow
{
    enum ClipKind { Text, Image, Files }

    class Clip
    {
        public string Id;
        public ClipKind Kind;
        /// <summary>The text, the file paths one per line, or an image's size such as "1920 x 1080".</summary>
        public string Text;
        public DateTime Time;
        public bool Pinned;
    }

    /// <summary>Remembers what was copied. Saved encrypted, so only this Windows account can read it.</summary>
    class Vault
    {
        const int MaxClips = 300, MaxImages = 40, MaxText = 200000;
        const long MaxPixels = 40L * 1000 * 1000;

        readonly Action<Action> post;
        readonly uint hidden = Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        readonly uint ignore = Native.RegisterClipboardFormat("Clipboard Viewer Ignore");
        readonly uint history = Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");
        readonly System.Windows.Forms.Timer saver = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer { Interval = 150 };
        readonly string images = Store.At("images");
        uint own;
        int tries, lastSkipped;

        public readonly List<Clip> Clips = new List<Clip>();
        public bool Paused;
        /// <summary>Copies left out since Burrow started because they looked like passwords.</summary>
        public int Skipped;
        public event Action Changed;

        public Vault(Action<Action> post)
        {
            this.post = post;
            saver.Tick += (s, e) => Save();
            retry.Tick += (s, e) => { retry.Stop(); Read(); };
            Load();
        }

        // ---- catching copies ----

        /// <summary>Windows calls this when something is copied. Nothing runs in between.</summary>
        public void ClipboardChanged()
        {
            if (Paused || Native.GetClipboardSequenceNumber() == own) return;
            tries = 0;
            Read();
        }

        void Read()
        {
            // Password managers mark what they copy so that apps like this one leave it alone.
            if (Native.IsClipboardFormatAvailable(hidden) || Native.IsClipboardFormatAvailable(ignore)) return;
            try
            {
                if (Native.IsClipboardFormatAvailable(history) && Forbidden()) return;
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText) return;
                    if (LooksSecret(text))
                    {
                        // Some apps announce one copy twice.
                        if (text.GetHashCode() != lastSkipped) Skipped++;
                        lastSkipped = text.GetHashCode();
                        return;
                    }
                    Add(new Clip { Kind = ClipKind.Text, Text = text });
                }
                else if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                    if (files.Count > 0 && files.Count <= 500) Add(new Clip { Kind = ClipKind.Files, Text = string.Join("\n", files) });
                }
                else if (Clipboard.ContainsImage())
                {
                    Image image = Clipboard.GetImage();
                    if (image == null) return;
                    if ((long)image.Width * image.Height > MaxPixels) { image.Dispose(); return; }
                    // Compressing a screenshot takes a moment, so it's done in the background.
                    ThreadPool.QueueUserWorkItem(x =>
                    {
                        byte[] png;
                        string size = image.Width + " x " + image.Height;
                        using (image) using (var ms = new MemoryStream()) { image.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
                        post(() => AddImage(png, size));
                    });
                }
            }
            catch (ExternalException)
            {
                // Another program is still using the clipboard.
                if (tries++ < 4) retry.Start();
            }
        }

        static bool Forbidden()
        {
            var data = Clipboard.GetData("CanIncludeInClipboardHistory") as MemoryStream;
            return data != null && data.Length >= 4 && data.ReadByte() == 0;
        }

        /// <summary>One "word" mixing capitals, small letters, digits and symbols, that isn't a link, path or email.</summary>
        public static bool LooksSecret(string text)
        {
            string t = text.Trim();
            if (t.Length < 8 || t.Length > 64 || t.Any(char.IsWhiteSpace) || t.Contains("://") || t.Contains("\\") || t.Contains("/") || t.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return false;
            if (t.IndexOf('@') > 0 && t.IndexOf('.', t.IndexOf('@')) > 0 && t.Count(c => c == '@') == 1) return false;
            // Brackets, quotes and semicolons mean code; dots, dashes and underscores are everywhere in file names.
            if (t.IndexOfAny(new[] { '(', ')', '{', '}', '[', ']', '<', '>', '"', '\'', ';', ',', '=' }) >= 0) return false;
            return t.Any(char.IsUpper) && t.Any(char.IsLower) && t.Any(char.IsDigit) && t.Any(c => !char.IsLetterOrDigit(c) && c != '.' && c != '-' && c != '_');
        }

        void AddImage(byte[] png, string size)
        {
            using (SHA256 sha = SHA256.Create())
            {
                string id = BitConverter.ToString(sha.ComputeHash(png), 0, 12).Replace("-", "");
                if (!Clips.Any(c => c.Id == id))
                {
                    try { Directory.CreateDirectory(images); File.WriteAllBytes(ImageFile(id), Protect(png)); }
                    catch (IOException) { return; }
                }
                Add(new Clip { Id = id, Kind = ClipKind.Image, Text = size });
            }
        }

        void Add(Clip clip)
        {
            Clip same = Clips.FirstOrDefault(c => c.Kind == clip.Kind && (clip.Kind == ClipKind.Image ? c.Id == clip.Id : c.Text == clip.Text));
            if (same != null) { Clips.Remove(same); clip = same; }
            if (clip.Id == null) clip.Id = Guid.NewGuid().ToString("N");
            clip.Time = DateTime.UtcNow;
            Clips.Insert(0, clip);
            foreach (Clip old in Clips.Where(c => !c.Pinned).Skip(MaxClips).Concat(Clips.Where(c => !c.Pinned && c.Kind == ClipKind.Image).Skip(MaxImages)).ToList()) Drop(old);
            Touch();
        }

        // ---- using them again ----

        public void Copy(Clip clip)
        {
            var data = new DataObject();
            if (clip.Kind == ClipKind.Text) data.SetText(clip.Text, TextDataFormat.UnicodeText);
            else if (clip.Kind == ClipKind.Files)
            {
                var list = new System.Collections.Specialized.StringCollection();
                list.AddRange(clip.Text.Split('\n'));
                data.SetFileDropList(list);
            }
            else using (Image image = LoadImage(clip)) { if (image == null) return; data.SetImage(new Bitmap(image)); }
            Clipboard.SetDataObject(data, true, 8, 40);
            own = Native.GetClipboardSequenceNumber();
            Clips.Remove(clip);
            clip.Time = DateTime.UtcNow;
            Clips.Insert(0, clip);
            Touch();
        }

        public Image LoadImage(Clip clip)
        {
            try
            {
                using (var ms = new MemoryStream(Unprotect(File.ReadAllBytes(ImageFile(clip.Id)))))
                using (Image image = Image.FromStream(ms)) return new Bitmap(image);
            }
            catch (IOException) { return null; }
            catch (CryptographicException) { return null; }
            catch (ArgumentException) { return null; }
        }

        public void Pin(Clip clip) { clip.Pinned = !clip.Pinned; Touch(); }
        public void Delete(Clip clip) { Drop(clip); Touch(); }
        public void Clear() { foreach (Clip c in Clips.Where(c => !c.Pinned).ToList()) Drop(c); Touch(); }

        void Drop(Clip clip)
        {
            Clips.Remove(clip);
            if (clip.Kind != ClipKind.Image) return;
            try { File.Delete(ImageFile(clip.Id)); }
            catch (IOException) { }
        }

        // ---- saving ----

        string ImageFile(string id) { return Path.Combine(images, id + ".bin"); }
        static byte[] Protect(byte[] data) { return ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser); }
        static byte[] Unprotect(byte[] data) { return ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser); }

        /// <summary>Waits a few seconds, so copying many things in a row saves once.</summary>
        void Touch()
        {
            saver.Stop();
            saver.Start();
            if (Changed != null) Changed();
        }

        public void Save()
        {
            saver.Stop();
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(1);
                w.Write(Clips.Count);
                foreach (Clip c in Clips) { w.Write(c.Id); w.Write((int)c.Kind); w.Write(c.Text); w.Write(c.Time.Ticks); w.Write(c.Pinned); }
                w.Flush();
                try { Directory.CreateDirectory(Store.Dir); Store.Replace(Store.At("clipboard.bin"), Protect(ms.ToArray())); }
                catch (IOException) { saver.Start(); }
            }
        }

        void Load()
        {
            string file = Store.At("clipboard.bin");
            if (!File.Exists(file)) return;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(Unprotect(File.ReadAllBytes(file))), Encoding.UTF8))
                {
                    if (r.ReadInt32() != 1) return;
                    for (int n = r.ReadInt32(); n > 0; n--)
                        Clips.Add(new Clip { Id = r.ReadString(), Kind = (ClipKind)r.ReadInt32(), Text = r.ReadString(), Time = new DateTime(r.ReadInt64(), DateTimeKind.Utc), Pinned = r.ReadBoolean() });
                }
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is CryptographicException || e is ArgumentException)) throw;
                // Keep the unreadable file instead of saving over it.
                try { File.Copy(file, file + ".damaged", true); } catch (IOException) { }
            }
        }
    }
}
