using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Burrow
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool quiet = args.Contains("/quiet");
            string first = args.FirstOrDefault(a => a != "/quiet" && a != "/all");
            try
            {
                switch (first)
                {
                    case "/agent": return RunAgent();
                    case "/storage": return Storage();
                    case "/games": return Games();
                    case "/uninstall": return Uninstall(quiet, args.Contains("/all"));
                    case "/install":
                        if (quiet) { Installer.Install(true, true); return 0; }
                        break;
                    case null:
                        if (Installer.RunningInstalled) return Games();
                        break;
                }
                Application.Run(new SetupForm());
                return 0;
            }
            catch (Exception e)
            {
                if (!quiet) MessageBox.Show(e.Message, "Burrow", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        static int RunAgent()
        {
            bool first;
            using (new Mutex(true, "BurrowAgent" + Store.Tag, out first))
            {
                if (!first) return 0;
                // Whatever else is running goes first.
                Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
                Application.Run(new Agent());
            }
            return 0;
        }

        static int Storage()
        {
            using (var o = new StorageOverlay()) { o.Open(); Application.Run(o); }
            return 0;
        }

        static int Games()
        {
            if (!Agent.Running) Process.Start(Application.ExecutablePath, "/agent");
            IntPtr open = Native.FindWindow(null, GamesWindow.Title);
            if (open != IntPtr.Zero)
            {
                if (Native.IsIconic(open)) Native.ShowWindow(open, 9);
                Native.SetForegroundWindow(open);
                return 0;
            }
            Application.Run(new GamesWindow());
            return 0;
        }

        static int Uninstall(bool quiet, bool all)
        {
            if (!quiet)
            {
                DialogResult answer = MessageBox.Show("Uninstall Burrow?\n\nYes also deletes your saved hours and copies.\nNo uninstalls it but keeps them for next time.", "Burrow", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Cancel) return 2;
                all = answer == DialogResult.Yes;
            }
            Installer.Uninstall(all);
            if (!quiet) MessageBox.Show("Burrow was uninstalled.", "Burrow", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
    }

    /// <summary>Installs for the current user only. No administrator rights, and nothing changed that uninstalling doesn't undo.</summary>
    static class Installer
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Burrow";
        static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Burrow");
        static readonly string App = Path.Combine(Folder, "Burrow.exe");
        static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Burrow.lnk");

        static string Self { get { return Assembly.GetExecutingAssembly().Location; } }
        public static bool RunningInstalled { get { return string.Equals(Self, App, StringComparison.OrdinalIgnoreCase); } }
        public static bool IsInstalled { get { return File.Exists(App); } }

        public static bool StartsWithWindows
        {
            get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("Burrow") != null; }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue("Burrow", "\"" + App + "\" /agent"); else k.DeleteValue("Burrow", false);
            }
        }

        public static void Install(bool startWithWindows, bool clipboard)
        {
            CloseRunning();
            Directory.CreateDirectory(Folder);
            // Copying the contents, not the file, leaves behind the "downloaded from the internet" tag,
            // which could make Windows show a warning at every start.
            if (!RunningInstalled) WriteApp(File.ReadAllBytes(Self));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(Shortcut);
            link.TargetPath = App;
            link.Description = "Your games and hours";
            link.Save();
            StartsWithWindows = startWithWindows;
            Store.SetSetting("clipboard", clipboard ? "on" : "off");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Burrow");
                k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(2));
                k.SetValue("DisplayIcon", App);
                k.SetValue("InstallLocation", Folder);
                k.SetValue("UninstallString", "\"" + App + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + App + "\" /uninstall /quiet");
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
                k.SetValue("EstimatedSize", (int)(new FileInfo(App).Length / 1024));
            }
        }

        public static void Open() { Process.Start(App); }
        public static void StartAgent() { Process.Start(App, "/agent"); }

        static void WriteApp(byte[] data)
        {
            for (int tries = 0; ; tries++)
            {
                try { File.WriteAllBytes(App, data); return; }
                catch (IOException) { if (tries == 20) throw new IOException("Burrow is still running. Quit it from the icon by the clock, then try again."); }
                Thread.Sleep(300);
            }
        }

        /// <summary>Asks the installed copy to save and close.</summary>
        static void CloseRunning()
        {
            Agent.Tell("quit");
            foreach (string title in new[] { GamesWindow.Title, "Burrow Storage" + Store.Tag })
            {
                IntPtr w = Native.FindWindow(null, title);
                if (w != IntPtr.Zero) Native.PostMessage(w, 0x10, IntPtr.Zero, IntPtr.Zero);
            }
            for (int i = 0; i < 30 && Agent.Running; i++) Thread.Sleep(100);
        }

        public static void Uninstall(bool data)
        {
            CloseRunning();
            StartsWithWindows = false;
            File.Delete(Shortcut);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            if (data && Directory.Exists(Store.Dir)) Directory.Delete(Store.Dir, true);
            if (!File.Exists(App)) return;
            // A program can't delete itself while running, so a short command does it just after exit.
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 4 127.0.0.1 >nul & del \"" + App + "\" & rmdir \"" + Folder + "\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
        }
    }

    /// <summary>The installer window.</summary>
    class SetupForm : Surface
    {
        bool start = true, clipboard = true, installed;
        readonly bool update = Installer.IsInstalled;

        public SetupForm()
        {
            Text = "Burrow Setup";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            if (!update) return;
            // Updating keeps what was chosen before.
            start = Installer.StartsWithWindows;
            clipboard = Store.Setting("clipboard", "on") == "on";
        }

        protected override void OnScaled() { ClientSize = new Size(P(480), P(380)); }

        protected override void Draw(Graphics g, int w, int h)
        {
            int x = P(28), wide = w - x * 2;
            Say(g, installed ? "Burrow is ready" : update ? "Update Burrow" : "Install Burrow", D(26), Theme.Text, R(x, P(22), wide, P(38)), TextFormatFlags.VerticalCenter);
            Say(g, installed ? "It's running by the clock. These work anywhere:" : "Three small tools that stay out of your way. Installs just for you, and you can remove it in Settings > Apps.", F(13), Theme.Muted, R(x, P(64), wide, P(40)), TextFormatFlags.WordBreak);
            int y = P(118);
            foreach (var t in new[] { new[] { "storage", "Storage", "what's filling your drive" }, new[] { "clipboard", "Clipboard", "copy old things again" }, new[] { "games", "Games", "hours on every account, and a Play button" } })
            {
                Say(g, t[1], F(14, true), Theme.Text, R(x, y, P(90), P(26)), TextFormatFlags.VerticalCenter);
                Say(g, t[2], F(13), Theme.Muted, R(x + P(86), y, wide - P(176), P(26)), TextFormatFlags.VerticalCenter);
                Say(g, Agent.KeyName(t[0]), F(12.5), Theme.Text, R(w - x - P(90), y, P(90), P(26)), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                y += P(32);
            }
            if (installed) { int right = w - x - Wide(g, "Open Burrow", F(13, true)) - P(28); Press(g, "Open Burrow", right, h - P(56), () => { Installer.Open(); Close(); }, true); return; }
            y += P(16);
            y = Check(g, "Start with Windows, so every hour gets counted", start, x, y, wide, () => start = !start);
            Check(g, "Save what I copy (encrypted, only on this PC)", clipboard, x, y, wide, () => clipboard = !clipboard);
            string go = update ? "Update" : "Install";
            int bx = w - x - Wide(g, go, F(13, true)) - P(28);
            Press(g, go, bx, h - P(56), Go, true);
            Press(g, "Cancel", bx - P(10) - Wide(g, "Cancel", F(13)) - P(28), h - P(56), Close);
        }

        int Check(Graphics g, string text, bool on, int x, int y, int w, Action click)
        {
            Rectangle r = R(x, y, w, P(28)), box = R(x, y + P(5), P(18), P(18));
            Fill(g, on ? Theme.AccentDeep : Over(r) ? Theme.Line : Theme.Hover, box, P(4));
            if (on) Say(g, "\uE73E", F(12, false, "Segoe MDL2 Assets"), Color.White, box, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Say(g, text, F(13), Theme.Text, R(x + P(28), y, w - P(28), P(28)), TextFormatFlags.VerticalCenter);
            Spotted(r, click);
            return y + P(30);
        }

        void Go()
        {
            Cursor = Cursors.WaitCursor;
            try { Installer.Install(start, clipboard); Installer.StartAgent(); installed = true; }
            catch (Exception e) { MessageBox.Show(this, e.Message, "Couldn't install", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { Cursor = Cursors.Default; }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            if (key == Keys.Enter) { if (installed) { Installer.Open(); Close(); } else Go(); Invalidate(); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }
    }
}
