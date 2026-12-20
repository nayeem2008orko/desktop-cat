// Runs the cat in a fake desktop: long random soak with sanity checks, plus filmstrips of each behaviour.
//   Simulate.exe <atlas.png> <output folder>
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace DesktopCat
{
    class FakeWorld : World
    {
        public Rectangle Window = new Rectangle(900, 600, 700, 300);
        public bool WindowOpen = true;
        public int FloorY = 1080;
        public FakeWorld() { Monitor = new Rectangle(0, 0, 1920, 1080); Cursor = new Point(700, 300); CursorIdle = 100; }
        public override int Floor { get { return FloorY; } }
        public override void Poll(double dt) { CursorIdle += dt; }
        public override void Scan(double x, double y)
        {
            Ledges.Clear();
            if (WindowOpen) Ledges.Add(new Ledge { Hwnd = (IntPtr)1, Left = Window.Left, Right = Window.Right, Top = Window.Top });
        }
        public override bool TryGetWindow(IntPtr h, out Rectangle b) { b = Window; return WindowOpen; }
        public void Move(int x, int y) { if (Cursor.X != x || Cursor.Y != y) CursorIdle = 0; Cursor = new Point(x, y); }
    }

    static class Simulate
    {
        const double Dt = 1 / 60.0;
        static SpriteSet art;

        static int Main(string[] a)
        {
            using (var s = File.OpenRead(a[0])) art = new SpriteSet(s, 0.85);
            Directory.CreateDirectory(a[1]);
            int bad = 0;
            for (int seed = 1; seed <= 6; seed++) bad += Soak(seed);

            Strip(a[1], "stretch", 0.18, 24, (c, w, i) => { if (i == 0) c.DoStretch(); });
            Strip(a[1], "nap", 0.45, 64, (c, w, i) => { if (i == 0) c.DoSleep(); });
            Strip(a[1], "click", 0.12, 32, (c, w, i) => { if (i == 0) c.Click(); });
            Strip(a[1], "chase", 0.1, 48, (c, w, i) => { w.Move(1500 + i % 3, i < 1500 ? 1000 : 800); if (i == 0) c.DoChase(); });
            Strip(a[1], "leap", 0.07, 48, (c, w, i) => { w.Move(890 + i % 3, 780); if (i == 0) c.DoChase(); });
            Strip(a[1], "walkrun", 0.06, 48, (c, w, i) => { w.Move(i < 70 ? 1700 : 300, 1040 + i % 2); if (i == 0) c.DoChase(); });
            Console.WriteLine(bad == 0 ? "PASS" : "FAIL: " + bad);
            return bad;
        }

        static int Soak(int seed)
        {
            var rng = new Random(seed * 77);
            var w = new FakeWorld();
            var cat = new Cat(w, art, new Random(seed));
            cat.Spawn();
            var time = new SortedDictionary<string, double>();
            double lastX = cat.X, lastY = cat.Y, stuck = 0, sleepOff = 0, onWindow = 0;
            string last = ""; int bad = 0, n = (int)(3 * 3600 / Dt); // three hours
            bool held = false;
            for (int i = 0; i < n; i++)
            {
                if (i % 600 < 200) w.Move((int)(960 + 900 * Math.Sin(i / 90.0)), (int)(600 + 450 * Math.Cos(i / 70.0)));
                if (rng.Next(60 * 90) == 0) cat.Click();
                if (rng.Next(60 * 400) == 0) { cat.Grab(); held = true; }
                if (held && rng.Next(90) == 0) { cat.Release(); held = false; }
                bool jolt = false;
                if (rng.Next(60 * 120) == 0) { w.Window.Offset(rng.Next(-60, 60), rng.Next(-20, 20)); jolt = true; }
                if (rng.Next(60 * 200) == 0) w.WindowOpen = !w.WindowOpen;
                if (rng.Next(60 * 60) == 0) w.FloorY = w.FloorY == 1080 ? 1020 : 1080; // auto-hide taskbar

                cat.Tick(Dt);
                double dx = Math.Abs(cat.X - lastX), dy = Math.Abs(cat.Y - lastY);
                if (!held && !jolt && (dx > 30 || dy > 60)) { bad++; Console.WriteLine("teleport {0:0},{1:0} during {2} t={3:0.0}", dx, dy, cat.Activity, i * Dt); }
                if (double.IsNaN(cat.X) || (!held && (cat.X < 0 || cat.X > 1920 || cat.Y > 1081))) { Console.WriteLine("out of bounds {0},{1}", cat.X, cat.Y); return bad + 1; }
                if (cat.Asleep && cat.Y < 1015) sleepOff += Dt;
                if (cat.Y < 1000) onWindow += Dt;
                string act = cat.Asleep ? "asleep" : cat.Activity;
                stuck = act == last ? stuck + Dt : 0; last = act;
                if (stuck > 240) { Console.WriteLine("stuck in " + act); bad++; stuck = 0; }
                double t; time.TryGetValue(act, out t); time[act] = t + Dt;
                lastX = cat.X; lastY = cat.Y;
            }
            Console.Write("seed " + seed + ":");
            foreach (var kv in time) Console.Write(" {0} {1:0}%", kv.Key, kv.Value * 100 / (n * Dt));
            Console.WriteLine(" | off floor {0:0}s, asleep off floor {1:0}s", onWindow, sleepOff);
            return bad + (sleepOff > 2 ? 1 : 0);
        }

        static unsafe void Strip(string dir, string name, double every, int shots, Action<Cat, FakeWorld, int> script)
        {
            var w = new FakeWorld { WindowOpen = false };
            var cat = new Cat(w, art, new Random(5));
            cat.Spawn();
            for (int i = 0; i < 170; i++) cat.Tick(Dt);
            const int cols = 8;
            int tile = 190, rows = (shots + cols - 1) / cols;
            using (var sheet = new Bitmap(cols * tile, rows * tile))
            using (var g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.FromArgb(70, 110, 160));
                int step = (int)Math.Round(every / Dt), shot = 0;
                for (int i = 0; shot < shots; i++)
                {
                    script(cat, w, i);
                    cat.Tick(Dt);
                    if (i % step != 0) continue;
                    using (var b = new Bitmap(art.W, art.H, PixelFormat.Format32bppPArgb))
                    {
                        var d = b.LockBits(new Rectangle(0, 0, art.W, art.H), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                        cat.Draw((byte*)d.Scan0);
                        b.UnlockBits(d);
                        int x = shot % cols * tile, y = shot / cols * tile;
                        g.DrawImageUnscaled(b, x, y);
                        g.DrawString(string.Format("{0} x{1:0} y{2:0}", cat.Activity, cat.X, cat.Y), SystemFonts.DefaultFont, Brushes.White, x + 4, y + 2);
                    }
                    shot++;
                }
                sheet.Save(Path.Combine(dir, name + ".png"));
            }
        }
    }
}
