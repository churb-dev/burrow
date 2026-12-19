using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Burrow
{
    /// <summary>The part that stays open: an icon by the clock, three shortcuts, and two listeners. It sleeps until Windows wakes it.</summary>
    class Agent : Form
    {
        public static readonly string Title = "Burrow background" + Store.Tag;
        static readonly string[] Actions = { "storage", "clipboard", "games", "settings", "reload", "quit" };
        static readonly int Message = Native.RegisterWindowMessage("Burrow.Tell");
        static readonly Dictionary<string, Keys> Defaults = new Dictionary<string, Keys>
        {
            { "storage", Keys.Control | Keys.Alt | Keys.S }, { "clipboard", Keys.Control | Keys.Alt | Keys.V }, { "games", Keys.Control | Keys.Alt | Keys.G }
        };

        readonly NotifyIcon tray = new NotifyIcon();
        readonly Vault vault;
        readonly Tracker tracker;
        readonly Timer trim = new Timer { Interval = 4000 };
        readonly HashSet<string> taken = new HashSet<string>();
        ClipOverlay clips;
        SettingsWindow settings;
        Process storage;
        bool ended;

        public Agent()
        {
            Text = Title;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            CreateHandle();
            vault = new Vault(Post) { Paused = Store.Setting("clipboard", "on") == "off" };
            tracker = new Tracker(Post);
            tracker.Start();
            Native.AddClipboardFormatListener(Handle);
            BindKeys();

            tray.Icon = new Icon(Theme.AppIcon, SystemInformation.SmallIconSize);
            tray.Text = "Burrow";
            tray.ContextMenuStrip = new ContextMenuStrip { ShowImageMargin = false, Renderer = new DarkMenu(), BackColor = Theme.Panel, ForeColor = Theme.Text };
            tray.ContextMenuStrip.Opening += (s, e) => FillMenu();
            FillMenu();
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Do("games"); };
            tray.Visible = true;
            trim.Tick += (s, e) => { trim.Stop(); Trim(); };
            trim.Start();
        }

        /// <summary>It never needs a window of its own.</summary>
        protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

        void Post(Action work)
        {
            try { BeginInvoke(work); }
            catch (InvalidOperationException) { } // Closing down.
        }

        // ---- talking to it from the other windows ----

        public static void Tell(string action)
        {
            IntPtr w = Native.FindWindow(null, Title);
            if (w != IntPtr.Zero) Native.PostMessage(w, Message, (IntPtr)Array.IndexOf(Actions, action), IntPtr.Zero);
        }

        public static bool Running { get { return Native.FindWindow(null, Title) != IntPtr.Zero; } }

        void Do(string action)
        {
            switch (action)
            {
                case "storage": ToggleStorage(); break;
                case "clipboard": ToggleClipboard(); break;
                case "games": Process.Start(Application.ExecutablePath, "/games"); break;
                case "settings":
                    if (settings == null) { settings = new SettingsWindow(this); settings.FormClosed += (s, e) => { settings = null; trim.Start(); }; settings.Show(); }
                    settings.Activate();
                    break;
                case "reload": tracker.Reload(); break;
                case "quit": End(); Application.Exit(); break;
            }
        }

        void ToggleStorage()
        {
            IntPtr w = Native.FindWindow(null, "Burrow Storage" + Store.Tag);
            if (w != IntPtr.Zero) { Native.PostMessage(w, 0x10, IntPtr.Zero, IntPtr.Zero); return; }
            if (storage != null)
            {
                if (!storage.HasExited && DateTime.Now - storage.StartTime < TimeSpan.FromSeconds(4)) return; // still opening
                storage.Dispose();
            }
            // A separate program, so everything it needs is given back the moment it closes.
            storage = Process.Start(Application.ExecutablePath, "/storage");
        }

        void ToggleClipboard()
        {
            if (clips != null) { clips.Close(); return; }
            clips = new ClipOverlay(vault, PauseClipboard);
            clips.FormClosed += (s, e) => { clips.Dispose(); clips = null; trim.Stop(); trim.Start(); };
            clips.Open();
        }

        public bool ClipboardPaused { get { return vault.Paused; } }

        public void PauseClipboard(bool pause)
        {
            vault.Paused = pause;
            Store.SetSetting("clipboard", pause ? "off" : "on");
        }

        // ---- shortcuts ----

        static Keys KeyOf(string action)
        {
            int saved;
            return int.TryParse(Store.Setting("key." + action, ""), out saved) ? (Keys)saved : Defaults[action];
        }

        public static string KeyName(string action) { return Describe(KeyOf(action)); }

        public static string Describe(Keys k)
        {
            Keys key = k & Keys.KeyCode;
            string name = key >= Keys.D0 && key <= Keys.D9 ? ((char)key).ToString() : new KeysConverter().ConvertToString(key);
            return ((k & Keys.Control) != 0 ? "Ctrl+" : "") + ((k & Keys.Alt) != 0 ? "Alt+" : "") + ((k & Keys.Shift) != 0 ? "Shift+" : "") + name;
        }

        public bool IsTaken(string action) { return taken.Contains(action); }

        public void ReleaseKeys() { for (int i = 0; i < 3; i++) Native.UnregisterHotKey(Handle, i); }

        public void BindKeys()
        {
            ReleaseKeys();
            taken.Clear();
            for (int i = 0; i < 3; i++)
            {
                Keys k = KeyOf(Actions[i]);
                uint mods = 0x4000u | ((k & Keys.Alt) != 0 ? 1u : 0) | ((k & Keys.Control) != 0 ? 2u : 0) | ((k & Keys.Shift) != 0 ? 4u : 0);
                if (!Native.RegisterHotKey(Handle, i, mods, (uint)(k & Keys.KeyCode))) taken.Add(Actions[i]);
            }
        }

        public void SetKey(string action, Keys key)
        {
            Store.SetSetting("key." + action, ((int)key).ToString());
            BindKeys();
        }

        void FillMenu()
        {
            ToolStripItemCollection items = tray.ContextMenuStrip.Items;
            items.Clear();
            foreach (var a in new[] { new[] { "Games", "games" }, new[] { "Storage", "storage" }, new[] { "Clipboard", "clipboard" } })
            {
                string action = a[1];
                items.Add(new ToolStripMenuItem(a[0], null, (s, e) => Do(action)) { ForeColor = Theme.Text, ShortcutKeyDisplayString = IsTaken(action) ? "shortcut in use" : KeyName(action) });
            }
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem(vault.Paused ? "Start saving copies again" : "Stop saving copies for now", null, (s, e) => PauseClipboard(!vault.Paused)) { ForeColor = Theme.Text });
            items.Add(new ToolStripMenuItem("Settings", null, (s, e) => Do("settings")) { ForeColor = Theme.Text });
            items.Add(new ToolStripMenuItem("Quit Burrow", null, (s, e) => Do("quit")) { ForeColor = Theme.Text });
        }

        // ---- Windows messages ----

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_CLIPBOARDUPDATE) { if (vault != null) vault.ClipboardChanged(); }
            else if (m.Msg == Native.WM_HOTKEY) Do(Actions[m.WParam.ToInt32()]);
            else if (m.Msg == Message && m.WParam.ToInt64() >= 0 && m.WParam.ToInt64() < Actions.Length) Do(Actions[m.WParam.ToInt32()]);
            else
            {
                if (m.Msg == Native.WM_ENDSESSION && m.WParam != IntPtr.Zero) End(); // Windows is shutting down.
                base.WndProc(ref m);
            }
        }

        void End()
        {
            if (ended) return;
            ended = true;
            tray.Visible = false;
            tracker.Dispose();
            vault.Save();
        }

        /// <summary>Hands memory that was only needed for an open panel back to Windows.</summary>
        static void Trim()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
        }
    }

    class SettingsWindow : Surface
    {
        readonly Agent agent;
        string capturing, problem;

        public SettingsWindow(Agent agent)
        {
            this.agent = agent;
            Text = "Burrow Settings" + Store.Tag;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
        }

        protected override void OnScaled() { ClientSize = new Size(P(480), P(430)); }

        protected override void Draw(Graphics g, int w, int h)
        {
            int x = P(24), y = P(20);
            Say(g, "Shortcuts", F(15, true), Theme.Text, R(x, y, w, P(22)));
            y += P(32);
            y = Shortcut(g, "Storage", "storage", x, y, w);
            y = Shortcut(g, "Clipboard", "clipboard", x, y, w);
            y = Shortcut(g, "Games", "games", x, y, w);
            Say(g, problem ?? (capturing != null ? "Press the new keys now, or Esc to keep the old ones." : "Click a shortcut to change it."), F(12.5), problem != null ? Theme.Text : Theme.Muted, R(x, y + P(2), w - x * 2, P(20)));
            y += P(44);
            y = Toggle(g, "Start with Windows", "Needed for counting hours and saving copies", Installer.StartsWithWindows, x, y, w, on => Installer.StartsWithWindows = on);
            y = Toggle(g, "Save what I copy", "Encrypted on this PC. Password managers are left out", !agent.ClipboardPaused, x, y, w, on => agent.PauseClipboard(!on));
            Press(g, "Open saved data", x, h - P(52), () => Process.Start("explorer.exe", "\"" + Store.Dir + "\""));
            Say(g, "Version " + Assembly.GetExecutingAssembly().GetName().Version.ToString(2), F(12), Theme.Faint, R(x, h - P(52), w - x * 2, P(32)), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }

        int Shortcut(Graphics g, string name, string action, int x, int y, int w)
        {
            bool now = capturing == action;
            Say(g, name, F(14), Theme.Text, R(x, y, P(160), P(34)), TextFormatFlags.VerticalCenter);
            if (agent.IsTaken(action) && !now) Say(g, "used by another app", F(12), Theme.Muted, R(x + P(90), y, w - x * 2 - P(260), P(34)), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            Rectangle r = R(w - x - P(160), y, P(160), P(32));
            Fill(g, now ? Theme.AccentDeep : Over(r) ? Theme.Line : Theme.Hover, r, P(6));
            Say(g, now ? "Press keys..." : Agent.KeyName(action), F(13), Theme.Text, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Spotted(r, () => { capturing = action; problem = null; agent.ReleaseKeys(); });
            return y + P(40);
        }

        int Toggle(Graphics g, string name, string about, bool on, int x, int y, int w, Action<bool> set)
        {
            Rectangle row = R(x, y, w - x * 2, P(44)), pill = R(w - x - P(42), y + P(10), P(42), P(22));
            Say(g, name, F(14), Theme.Text, R(x, y + P(2), w, P(20)));
            Say(g, about, F(12), Theme.Muted, R(x, y + P(23), w - x * 2 - P(50), P(18)));
            Fill(g, on ? Theme.Accent : Theme.Line, pill, P(11));
            Fill(g, Color.White, R(on ? pill.Right - P(19) : pill.X + P(3), pill.Y + P(3), P(16), P(16)), P(8));
            Spotted(row, () => set(!on), on ? "Turn off" : "Turn on");
            return y + P(52);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (capturing == null)
            {
                if (key == Keys.Escape) { Close(); return true; }
                return base.ProcessCmdKey(ref msg, key);
            }
            Keys code = key & Keys.KeyCode;
            if (code == Keys.ControlKey || code == Keys.ShiftKey || code == Keys.Menu) return true; // still holding
            string action = capturing;
            capturing = null;
            if (code == Keys.Escape) agent.BindKeys();
            else if ((key & (Keys.Control | Keys.Alt)) == 0) { problem = "Use Ctrl or Alt with it, so it doesn't get in the way of typing."; agent.BindKeys(); }
            else agent.SetKey(action, key);
            Invalidate();
            return true;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (capturing == null) return;
            capturing = null;
            agent.BindKeys();
            Invalidate();
        }
    }
}
