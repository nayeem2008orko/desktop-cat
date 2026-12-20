using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Desktop Cat")]
[assembly: AssemblyProduct("Desktop Cat")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace DesktopCat
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (new Mutex(true, "DesktopCat.SingleInstance", out first))
            {
                if (!first) return; // one cat per computer
                Application.EnableVisualStyles();
                Application.Run(new CatWindow());
            }
        }
    }

    /// <summary>Per-pixel transparent, always-on-top window that never takes focus.</summary>
    class CatWindow : Form
    {
        static readonly string[] SizeNames = { "Small", "Medium", "Large" };
        static readonly double[] SizeScales = { 0.5, 0.68, 0.95 };

        readonly DesktopWorld world;
        readonly Cat cat;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly double dpi;
        int size = 1;

        SpriteSet art;
        IntPtr memDc, bitmap, oldBitmap, bits;

        readonly Stopwatch watch = Stopwatch.StartNew();
        double lastTime, nextTopmost;
        int tickPending, stillTicks;
        volatile bool closing, drowsy;
        long lastLook = -1;
        Point lastPos, lastCursor;
        bool clickable, wasOver;
        bool pressed;
        Point pressAt;
        IntPtr focusBeforeMenu;

        public CatWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = "Desktop Cat";
            Cursor = Cursors.Hand;

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX / 96.0;
            bool chase = LoadSettings();
            LoadArt();
            world = new DesktopWorld(Handle);
            cat = new Cat(world, art, new Random()) { ChaseEnabled = chase };
            cat.Spawn();

            menu = BuildMenu();
            tray = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath), Text = "Desktop Cat", ContextMenuStrip = menu, Visible = true };

            new Thread(Pulse) { IsBackground = true, Name = "pulse" }.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                           | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
                return p;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------ frame loop

        /// <summary>Paces ticks to the display refresh (at most ~90 per second), and slower while nothing moves.</summary>
        void Pulse()
        {
            var sinceTick = Stopwatch.StartNew();
            while (!closing)
            {
                var t = Stopwatch.StartNew();
                if (drowsy) Thread.Sleep(33);
                else if (Native.DwmFlush() != 0 || t.ElapsedMilliseconds < 2) Thread.Sleep(10);
                if (sinceTick.Elapsed.TotalMilliseconds < 11) continue;
                sinceTick.Restart();
                if (Interlocked.Exchange(ref tickPending, 1) == 1) continue;
                try { BeginInvoke((Action)Tick); }
                catch (InvalidOperationException) { return; } // window is gone
            }
        }

        void Tick()
        {
            tickPending = 0;
            if (closing) return;
            double now = watch.Elapsed.TotalSeconds;
            cat.Tick(now - lastTime);
            lastTime = now;
            UpdateMouse();

            if (now > nextTopmost && !menu.Visible)
            {
                nextTopmost = now + 1;
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }

            var pos = new Point(cat.WindowX, cat.WindowY);
            long look = cat.Look();
            bool changed = look != lastLook || pos != lastPos;
            if (changed) Present(pos);
            stillTicks = changed ? 0 : stillTicks + 1;
            drowsy = !pressed && (cat.Asleep || stillTicks > 10);
            lastLook = look;
            lastPos = pos;
        }

        /// <summary>
        /// Clicks pass straight through the cat unless you moved the pointer onto it yourself, so a cat that
        /// wanders under your cursor can never steal a click meant for the app below.
        /// </summary>
        void UpdateMouse()
        {
            if (pressed && !Capture) EndPress(false);
            if (pressed && !cat.Held)
            {
                int dx = world.Cursor.X - pressAt.X, dy = world.Cursor.Y - pressAt.Y;
                if (dx * dx + dy * dy > 36 * dpi * dpi) cat.Grab();
            }

            bool over = cat.HitTest(world.Cursor);
            if (over && !wasOver)
            {
                int mouse = Math.Abs(world.Cursor.X - lastCursor.X) + Math.Abs(world.Cursor.Y - lastCursor.Y);
                int self = Math.Abs(cat.WindowX - lastPos.X) + Math.Abs(cat.WindowY - lastPos.Y);
                SetClickable(mouse > self);
            }
            else if (!over && !pressed) SetClickable(false);
            wasOver = over;
            lastCursor = world.Cursor;
        }

        void SetClickable(bool on)
        {
            if (on == clickable) return;
            clickable = on;
            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, on ? ex & ~Native.WS_EX_TRANSPARENT : ex | Native.WS_EX_TRANSPARENT);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            pressed = true;
            Capture = true;
            pressAt = world.Cursor;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) EndPress(true);
            else if (e.Button == MouseButtons.Right)
            {
                // A popup menu only closes on an outside click if its owner is in the foreground; hand focus back after.
                focusBeforeMenu = Native.GetForegroundWindow();
                Native.SetForegroundWindow(Handle);
                menu.Show(Control.MousePosition);
            }
        }

        void EndPress(bool click)
        {
            if (!pressed) return;
            pressed = false;
            Capture = false;
            if (cat.Held) cat.Release();
            else if (click) cat.Click();
        }

        // ------------------------------------------------------------------ drawing

        void LoadArt()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("cat_atlas.png"))
                art = new SpriteSet(s, SizeScales[size] * dpi);

            FreeCanvas();
            var h = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = art.W, biHeight = -art.H, biPlanes = 1, biBitCount = 32 };
            memDc = Native.CreateCompatibleDC(IntPtr.Zero);
            bitmap = Native.CreateDIBSection(memDc, ref h, 0, out bits, IntPtr.Zero, 0);
            oldBitmap = Native.SelectObject(memDc, bitmap);
            lastLook = -1;
        }

        void FreeCanvas()
        {
            if (memDc == IntPtr.Zero) return;
            Native.SelectObject(memDc, oldBitmap);
            Native.DeleteObject(bitmap);
            Native.DeleteDC(memDc);
            memDc = IntPtr.Zero;
        }

        unsafe void Present(Point pos)
        {
            cat.Draw((byte*)bits);
            var dst = new Native.POINT { X = pos.X, Y = pos.Y };
            var src = new Native.POINT();
            var sz = new Native.SIZE { W = art.W, H = art.H };
            var blend = new Native.BLENDFUNCTION { SourceAlpha = 255, Format = 1 };
            Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref sz, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
        }

        // ------------------------------------------------------------------ menu & settings

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Chase the cursor", null, delegate { cat.DoChase(); });
            m.Items.Add("Play", null, delegate { cat.DoPlay(); });
            m.Items.Add("Stretch", null, delegate { cat.DoStretch(); });
            m.Items.Add("Take a nap", null, delegate { cat.DoSleep(); });
            m.Items.Add(new ToolStripSeparator());

            var sizes = new ToolStripMenuItem("Size");
            for (int i = 0; i < SizeNames.Length; i++)
            {
                int index = i;
                sizes.DropDownItems.Add(SizeNames[i], null, delegate { size = index; LoadArt(); cat.SetArt(art); SaveSettings(); });
            }
            m.Items.Add(sizes);

            var chase = new ToolStripMenuItem("Chases cursor on its own");
            chase.Click += delegate { cat.ChaseEnabled = !cat.ChaseEnabled; SaveSettings(); };
            m.Items.Add(chase);

            var startup = new ToolStripMenuItem("Start with Windows");
            startup.Click += delegate { StartWithWindows = !StartWithWindows; };
            m.Items.Add(startup);

            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Goodbye, cat", null, delegate { Close(); });

            m.Opening += delegate
            {
                for (int i = 0; i < SizeNames.Length; i++) ((ToolStripMenuItem)sizes.DropDownItems[i]).Checked = i == size;
                chase.Checked = cat.ChaseEnabled;
                startup.Checked = StartWithWindows;
            };
            m.Closed += delegate
            {
                if (focusBeforeMenu != IntPtr.Zero) Native.SetForegroundWindow(focusBeforeMenu);
                focusBeforeMenu = IntPtr.Zero;
            };
            return m;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static bool StartWithWindows
        {
            get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("DesktopCat") != null; }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue("DesktopCat", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("DesktopCat", false);
            }
        }

        static string SettingsFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopCat", "settings.txt"); }
        }

        /// <summary>Two lines: size index, and whether the cat chases on its own. Returns the latter.</summary>
        bool LoadSettings()
        {
            try
            {
                string[] lines = File.ReadAllLines(SettingsFile);
                size = Math.Max(0, Math.Min(SizeNames.Length - 1, int.Parse(lines[0])));
                return bool.Parse(lines[1]);
            }
            catch (Exception) { return true; } // first run, or unreadable: defaults
        }

        void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile));
                File.WriteAllLines(SettingsFile, new[] { size.ToString(), cat.ChaseEnabled.ToString() });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closing = true;
            tray.Visible = false;
            tray.Dispose();
            FreeCanvas();
            base.OnFormClosed(e);
        }
    }
}
