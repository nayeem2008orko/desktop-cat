using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;

namespace DesktopCat
{
    /// <summary>
    /// The cat: physics, animation and behaviour. Behaviours are coroutines - each "yield return null" waits
    /// one tick, and yielding another routine runs it to completion first. Distances marked "* S" are in
    /// sprite pixels, so the cat moves proportionally at every size.
    /// </summary>
    class Cat
    {
        enum Posture { Stand, Sit, Lie }

        public double X, Y;                 // feet, in screen pixels
        public bool ChaseEnabled = true;
        public bool Asleep { get; private set; }
        public bool Held { get; private set; }
        public string Activity { get; private set; }

        readonly World world;
        readonly Random rng;
        SpriteSet art;
        double S { get { return art.Scale; } }

        double dt, clock, nextScan;
        double energy = 1;

        // physics
        bool air;
        double vx, vy;
        IntPtr support;                     // window the cat stands on, or zero for the floor
        Rectangle supportBounds;
        IntPtr passThrough;                 // window to ignore while dropping off it

        // animation
        Posture posture = Posture.Sit;
        bool left;                          // facing
        int frame = SpriteSet.Id(Row.Sit, 0), oldFrame;
        bool oldLeft, shownLeft;            // facing each of those frames was shown with
        double fade = 1, fadeTime = 0.06;
        double squash, squashV;             // spring; positive = flattened
        double breath;
        double gait;                        // position in the walk / run cycle, in frames

        // interaction
        double petted;                      // how much the cursor has recently stroked the cat
        double lastPet = -10;
        Point lastCursor;
        readonly Queue<double> clicks = new Queue<double>();
        double chaseUntil;
        readonly Queue<PointF> dragTrail = new Queue<PointF>();

        readonly Stack<IEnumerator> brain = new Stack<IEnumerator>();
        string lastPick = "";

        class Particle { public int Kind; public double X, Y, Age, Life, Sway, Size; }
        readonly List<Particle> particles = new List<Particle>();

        public Cat(World world, SpriteSet art, Random rng)
        {
            this.world = world; this.art = art; this.rng = rng;
            Activity = "";
        }

        public void SetArt(SpriteSet a) { art = a; }

        /// <summary>Puts the cat just above the screen so it drops in.</summary>
        public void Spawn()
        {
            world.Poll(0);
            world.Scan(world.Cursor.X, world.Cursor.Y);
            X = world.Monitor.Left + world.Monitor.Width * (0.25 + rng.NextDouble() * 0.5);
            Y = world.Monitor.Top + 40 * S;
            world.Scan(X, Y);
            StartFall();
        }

        // =====================================================================  tick

        public void Tick(double seconds)
        {
            dt = Math.Min(seconds, 0.05);
            clock += dt;
            world.Poll(dt);
            bool scanned = clock >= nextScan;
            if (scanned) { nextScan = clock + 0.35; world.Scan(X, Y); }

            if (Held) Drag(); else Physics(scanned);
            FeelPetting();
            energy = Math.Max(0, Math.Min(1, energy + (Asleep ? dt / 100 : -dt / 420)));
            Think();

            fade = Math.Min(1, fade + dt / fadeTime);
            squashV += (-squash * 420 - squashV * 24) * dt;
            squash += squashV * dt;
            breath += dt;
            for (int i = particles.Count - 1; i >= 0; i--)
            {
                Particle p = particles[i];
                p.Age += dt;
                p.Y -= 26 * S * dt;
                if (p.Age > p.Life) particles.RemoveAt(i);
            }
        }

        void Think()
        {
            for (int guard = 0; guard < 50; guard++)
            {
                if (brain.Count == 0) brain.Push(Choose());
                IEnumerator top = brain.Peek();
                if (!top.MoveNext()) { brain.Pop(); continue; }
                var child = top.Current as IEnumerator;
                if (child == null) return;
                brain.Push(child);
            }
        }

        void Interrupt(string activity, IEnumerator routine)
        {
            brain.Clear();
            Asleep = false;
            Activity = activity;
            brain.Push(routine);
        }

        // =====================================================================  physics

        double Gravity { get { return 2500 * S; } }
        double MinX { get { return world.Monitor.Left + 60 * S; } }
        double MaxX { get { return world.Monitor.Right - 60 * S; } }
        double ClampX(double x) { return Math.Max(MinX, Math.Min(MaxX, x)); }

        void Physics(bool scanned)
        {
            if (!air)
            {
                X = ClampX(X);
                if (support == IntPtr.Zero)
                {
                    double floor = world.Floor, step = 1400 * dt; // glide with a sliding taskbar instead of snapping
                    Y = Math.Abs(floor - Y) > 250 * S ? floor : Y + Math.Max(-step, Math.Min(step, floor - Y));
                    return;
                }
                Rectangle now;
                if (!world.TryGetWindow(support, out now)) { StartFall(); return; }
                X = ClampX(X + now.Left - supportBounds.Left); // ride along when the window is dragged
                Y = now.Top;
                supportBounds = now;
                if (X < now.Left || X > now.Right || Y - 60 * S < world.Monitor.Top || Y > world.Floor) StartFall();
                else if (scanned && !OnVisibleEdge()) StartFall();
                return;
            }

            double before = Y;
            vy = Math.Min(vy + Gravity * dt, 2600 * S);
            X = ClampX(X + vx * dt);
            Y += vy * dt;
            if (vy <= 0) return;
            foreach (Ledge l in world.Ledges)
                if (l.Hwnd != passThrough && before <= l.Top + 1 && Y >= l.Top && X > l.Left + 8 * S && X < l.Right - 8 * S
                    && l.Top - 110 * S > world.Monitor.Top && l.Top < world.Floor - 10 && world.TryGetWindow(l.Hwnd, out supportBounds))
                {
                    Land(l.Top, l.Hwnd);
                    return;
                }
            if (Y >= world.Floor) Land(world.Floor, IntPtr.Zero);
        }

        bool OnVisibleEdge()
        {
            foreach (Ledge l in world.Ledges)
                if (l.Hwnd == support && X >= l.Left - 4 && X <= l.Right + 4) return true;
            return false;
        }

        void Land(double y, IntPtr on)
        {
            Y = y;
            support = on;
            passThrough = IntPtr.Zero;
            air = false;
            squashV = Math.Min(5.5, 1.5 + vy / (450 * S));
            vx = vy = 0;
        }

        void StartFall()
        {
            air = true;
            passThrough = support;
            support = IntPtr.Zero;
            Interrupt("falling", Fall());
        }

        // =====================================================================  animation helpers

        void Show(Row row, int f, double fadeSeconds = 0.06)
        {
            int id = SpriteSet.Id(row, f);
            if (id == frame && left == shownLeft) return;
            oldFrame = frame; oldLeft = shownLeft;
            frame = id; shownLeft = left;
            fade = 0; fadeTime = fadeSeconds;
        }

        IEnumerator Hold(double seconds)
        {
            for (double end = clock + seconds; clock < end; ) yield return null;
        }

        IEnumerator Pose(Row row, int f, double ms, double fadeMs = 60)
        {
            Show(row, f, fadeMs / 1000);
            yield return Hold(ms / 1000);
        }

        /// <summary>Moves between standing, sitting and lying through the in-between poses.</summary>
        IEnumerator To(Posture p)
        {
            Posture from = posture;
            if (from == p) yield break;
            posture = p;
            if (from == Posture.Lie)
            {
                yield return Pose(Row.Jump, 6, 260, 200);
                if (p == Posture.Sit) yield return Pose(Row.Turn, 6, 120, 90);
            }
            else if (from == Posture.Stand && p == Posture.Sit)
            {
                yield return Pose(Row.Turn, 6, 130, 90);
                yield return Pose(Row.Turn, 3, 130, 90);
            }
            else if (from == Posture.Sit && p == Posture.Stand)
            {
                yield return Pose(Row.Turn, 3, 90, 70);
                yield return Pose(Row.Turn, 6, 110, 80);
            }
            if (p == Posture.Stand) yield return Pose(Row.Jump, 0, 90, 80);
            if (p == Posture.Sit) yield return Pose(Row.Sit, 0, 120, 90);
            if (p == Posture.Lie)
            {
                if (from == Posture.Sit) yield return Pose(Row.Sit, 4, 420, 110);
                yield return Pose(Row.Jump, 6, 380, 200);
                yield return Pose(Row.Sleep, 0, 400, 350);
            }
        }

        /// <summary>Turns around by looking towards the viewer half-way.</summary>
        IEnumerator Face(bool toLeft)
        {
            if (left == toLeft) yield break;
            if (posture == Posture.Sit)
            {
                yield return Pose(Row.Turn, 3, 70);
                yield return Pose(Row.Turn, 2, 80);
                yield return Pose(Row.Turn, 0, 110);
                left = toLeft;
                yield return Pose(Row.Turn, 2, 80);
                yield return Pose(Row.Turn, 3, 70);
                yield return Pose(Row.Sit, 0, 80);
            }
            else
            {
                yield return Pose(Row.Play, 7, 70, 50);
                left = toLeft;
                yield return Pose(Row.Play, 7, 70, 50);
            }
        }

        void Emit(int kind, double x, double y, double size = 1)
        {
            particles.Add(new Particle { Kind = kind, X = (left ? -x : x) * S, Y = -y * S, Life = 1.7, Size = size, Sway = rng.NextDouble() * 6 });
        }

        double Rand(double a, double b) { return a + (b - a) * rng.NextDouble(); }

        // =====================================================================  movement

        /// <summary>Walks or runs to a (possibly moving) target. Leg speed follows ground speed, so paws don't slide.</summary>
        IEnumerator Go(Func<double> target, double topSpeed, Func<bool> stop = null)
        {
            yield return To(Posture.Stand);
            double v = 0;
            bool running = false;
            for (double giveUp = clock + 25; clock < giveUp; )
            {
                if (stop != null && stop()) break;
                double d = ClampX(target()) - X;
                bool wrongWay = (d < 0) != left;
                if (Math.Abs(d) < 4 * S) break;
                if (wrongWay && v < 60 * S)
                {
                    v = 0;
                    yield return Face(d < 0);
                    continue;
                }
                double want = wrongWay ? 0 : Math.Min(topSpeed * S, Math.Sqrt(2 * 700 * S * Math.Abs(d)) * 0.8 + 12 * S);
                double acc = (want < v ? 1400 : 650) * S * dt;
                v += Math.Max(-acc, Math.Min(acc, want - v));
                X = ClampX(X + (left ? -v : v) * dt);

                running = running ? v > 165 * S : v > 210 * S;
                gait = (gait + v * dt / ((running ? 30 : 13) * S)) % 8;
                Show(running ? Row.Run : Row.Walk, (int)gait, Math.Min(0.045, 7 * S / Math.Max(v, 1)));
                yield return null;
            }
            Show(Row.Jump, 0, 0.09);
        }

        const double WalkSpeed = 105, RunSpeed = 400;

        IEnumerator WalkTo(double x) { return Go(() => x, WalkSpeed * Rand(0.85, 1.15)); }
        IEnumerator RunTo(double x) { return Go(() => x, RunSpeed * Rand(0.85, 1.1)); }

        /// <summary>Crouches and leaps along an arc that comes down at (tx, ty).</summary>
        IEnumerator Leap(double tx, double ty, double extraHeight = 45)
        {
            yield return To(Posture.Stand);
            if (Math.Abs(tx - X) > 8 * S) yield return Face(tx < X);
            squashV = 2.2;
            yield return Pose(Row.Jump, 6, 190, 80);
            yield return Pose(Row.Jump, 1, 50, 40);

            double rise = Y - ty, apex = Math.Max(rise, 0) + extraHeight * S;
            double launch = Math.Sqrt(2 * Gravity * apex);
            double time = launch / Gravity + Math.Sqrt(2 * (apex - rise) / Gravity);
            vy = -launch;
            vx = (ClampX(tx) - X) / time;
            passThrough = rise < -5 ? support : IntPtr.Zero;
            support = IntPtr.Zero;
            air = true;
            squashV = -2.5;
            yield return InAir(launch);
        }

        IEnumerator InAir(double launch)
        {
            while (air)
            {
                if (vy < -0.5 * launch) Show(Row.Jump, 2, 0.07);
                else if (vy < 0.15 * launch) Show(Row.Jump, 3, 0.09);
                else if (vy < 0.6 * launch) Show(Row.Jump, 4, 0.09);
                else Show(Row.Jump, 5, 0.09);
                yield return null;
            }
            posture = Posture.Stand;
            yield return Pose(Row.Jump, 6, 130, 40);
            yield return Pose(Row.Jump, 7, 90);
            yield return Pose(Row.Jump, 0, 80);
        }

        IEnumerator Fall()
        {
            posture = Posture.Stand;
            yield return InAir(700 * S);
            if (clock < chaseUntil) { Activity = "chase"; yield return Chase(); }
        }

        /// <summary>Gets off a window and back to the taskbar.</summary>
        IEnumerator HopDown()
        {
            if (support == IntPtr.Zero) yield break;
            Rectangle w = supportBounds;
            double toLeft = w.Left - 70 * S, toRight = w.Right + 70 * S;
            bool leftOk = toLeft > MinX, rightOk = toRight < MaxX;
            double land = X;
            if (leftOk && (!rightOk || X - w.Left < w.Right - X)) land = toLeft;
            else if (rightOk) land = toRight;
            if (land != X) yield return WalkTo(land < X ? w.Left + 25 * S : w.Right - 25 * S);
            yield return Leap(land, world.Floor, 25);
        }

        // =====================================================================  activities

        IEnumerator Choose()
        {
            var names = new List<string>();
            var weights = new List<double>();
            Action<string, double> add = (n, w) => { if (w > 0 && n != lastPick) { names.Add(n); weights.Add(w); } };

            Ledge perch;
            bool canClimb = FindPerch(out perch);
            bool mouseActive = world.CursorIdle < 6 && world.Monitor.Contains(world.Cursor);
            double lively = 0.35 + energy;

            add("stroll", 26);
            add("sit", 22);
            add("zoomies", 9 * lively);
            add("play", 12 * lively);
            add("stretch", 8);
            add("hop", 6 * lively);
            add("climb", canClimb ? 13 * lively : 0);
            add("hopdown", support != IntPtr.Zero ? 16 : 0);
            add("chase", ChaseEnabled && mouseActive ? 14 * lively : 0);
            add("sleep", world.UserIdle > 240 ? 200 : energy < 0.15 ? 120 : energy < 0.5 ? 9 : 2);

            double total = 0;
            foreach (double w in weights) total += w;
            double roll = rng.NextDouble() * total;
            int i = 0;
            while (i < names.Count - 1 && (roll -= weights[i]) > 0) i++;

            Activity = lastPick = names[i];
            switch (names[i])
            {
                case "stroll": return Stroll();
                case "zoomies": return Zoomies();
                case "play": return Play();
                case "stretch": return Stretch();
                case "hop": return Hop();
                case "climb": return Climb(perch);
                case "hopdown": return HopDown();
                case "chase": chaseUntil = clock + Rand(8, 14); return Chase();
                case "sleep": return Sleep();
                default: return SitAround(Rand(5, 14));
            }
        }

        double RandomSpot(double minDistance)
        {
            double a = MinX, b = MaxX;
            if (support != IntPtr.Zero)
                foreach (Ledge l in world.Ledges)
                    if (l.Hwnd == support && X >= l.Left - 4 && X <= l.Right + 4)
                    {
                        a = Math.Max(a, l.Left + 30 * S); b = Math.Min(b, l.Right - 30 * S);
                    }
            if (b <= a) return X;
            for (int i = 0; i < 20; i++)
            {
                double x = Rand(a, b);
                if (Math.Abs(x - X) >= minDistance) return x;
            }
            return X - a > b - X ? a : b;
        }

        IEnumerator Stroll()
        {
            double hop = Rand(120, 650) * S;
            double x = X + (rng.Next(2) == 0 ? -hop : hop);
            double spot = RandomSpot(90 * S);
            if (Math.Abs(spot - X) > hop && support == IntPtr.Zero && x > MinX && x < MaxX) spot = x;
            yield return WalkTo(spot);
            if (rng.Next(3) == 0) yield return Pose(Row.Play, 7, Rand(500, 1200), 110); // pause and glance at you
            else yield return Hold(Rand(0.2, 0.8));
        }

        IEnumerator Zoomies()
        {
            int laps = rng.Next(1, 4);
            for (int i = 0; i < laps; i++)
            {
                yield return RunTo(RandomSpot(250 * S));
                if (rng.Next(2) == 0) yield return Hold(Rand(0.1, 0.4));
            }
            energy -= 0.05 * laps;
        }

        IEnumerator Hop()
        {
            double far = X + (left ? -1 : 1) * Rand(0, 110) * S;
            if (support != IntPtr.Zero) far = X;
            yield return Leap(far, Y, Rand(40, 95));
        }

        IEnumerator Blink(double ms)
        {
            yield return Pose(Row.Sit, 4, ms, 45);
            yield return Pose(Row.Sit, 0, 60, 45);
        }

        IEnumerator SitAround(double seconds)
        {
            yield return To(Posture.Sit);
            double end = clock + seconds;
            while (clock < end)
            {
                // Watch the cursor when it is moving nearby.
                double dx = world.Cursor.X - X;
                if (world.CursorIdle < 1 && Math.Abs(dx) > 60 * S && Math.Abs(dx) < 600 * S) yield return Face(dx < 0);

                switch (rng.Next(7))
                {
                    case 0: // look at the viewer
                        yield return Pose(Row.Turn, 3, 90);
                        yield return Pose(Row.Turn, 2, 110);
                        yield return Pose(Row.Turn, 0, Rand(700, 1600), 80);
                        yield return Pose(Row.Turn, 2, 110);
                        yield return Pose(Row.Turn, 3, 110);
                        yield return Pose(Row.Sit, 0, 200, 80);
                        break;
                    case 1: // contented squint
                        yield return Pose(Row.Turn, 3, 120, 90);
                        yield return Pose(Row.Turn, 4, Rand(500, 900), 120);
                        yield return Pose(Row.Turn, 6, Rand(300, 700), 120);
                        yield return Pose(Row.Turn, 3, 120, 90);
                        yield return Pose(Row.Sit, 0, 200, 90);
                        break;
                    case 2: yield return Blink(100); yield return Hold(0.12); yield return Blink(100); break;
                    case 3: yield return Blink(650); break; // slow blink: cat for "I trust you"
                    default: yield return Blink(120); break;
                }
                yield return Hold(Rand(0.9, 2.8));
            }
        }

        IEnumerator Stretch()
        {
            yield return To(Posture.Stand);
            yield return Pose(Row.Stretch, 0, 650, 140);
            yield return Pose(Row.Stretch, 6, 170, 120);
            yield return Pose(Row.Stretch, 1, 180, 110);
            yield return Pose(Row.Stretch, 3, 260, 110);
            yield return Pose(Row.Stretch, 5, 900, 130);
            yield return Pose(Row.Stretch, 4, 260, 110);
            yield return Pose(Row.Stretch, 6, 190, 110);
            yield return Pose(Row.Stretch, 7, 250, 110);
        }

        IEnumerator Swat(int times)
        {
            posture = Posture.Sit;
            for (int i = 0; i < times; i++)
            {
                yield return Pose(Row.Play, 2, 110);
                yield return Pose(Row.Play, 5, 120, 45);
                yield return Pose(Row.Play, 6, 100, 45);
                yield return Pose(Row.Play, 5, 90, 45);
                yield return Pose(Row.Play, 4, 120);
            }
        }

        IEnumerator Play()
        {
            yield return To(Posture.Sit);
            int rounds = rng.Next(2, 5);
            for (int i = 0; i < rounds; i++)
            {
                if (rng.Next(2) == 0) yield return Swat(rng.Next(1, 3));
                else // roll back and bat with both paws
                {
                    yield return Pose(Row.Play, 2, 130);
                    for (int k = rng.Next(2, 4); k > 0; k--)
                    {
                        yield return Pose(Row.Play, 1, 170, 80);
                        yield return Pose(Row.Play, 3, 170, 80);
                    }
                    yield return Pose(Row.Play, 2, 150, 80);
                }
                yield return Pose(Row.Play, 4, Rand(150, 600));
            }
            yield return Pose(Row.Sit, 0, 300, 90);
        }

        bool FindPerch(out Ledge perch)
        {
            perch = new Ledge();
            var options = new List<Ledge>();
            foreach (Ledge l in world.Ledges)
                if (l.Hwnd != support && l.Right - l.Left > 140 * S && l.Top - 130 * S > world.Monitor.Top
                    && Y - l.Top > 35 * S && Y - l.Top < 800 * S) options.Add(l);
            if (options.Count == 0) return false;
            perch = options[rng.Next(options.Count)];
            return true;
        }

        IEnumerator Climb(Ledge l)
        {
            double margin = 45 * S;
            double spot = ClampX(Math.Max(l.Left + margin, Math.Min(l.Right - margin, X + Rand(-150, 150) * S)));
            double takeoff = spot + (X < spot ? -1 : 1) * 90 * S;
            if (support == IntPtr.Zero && Math.Abs(takeoff - X) > 60 * S) yield return RunTo(takeoff);

            // Look up, then go - if the window is still where it was.
            yield return Pose(Row.Jump, 1, 350, 90);
            Rectangle now;
            if (!world.TryGetWindow(l.Hwnd, out now) || now.Top != l.Top) yield break;
            yield return Leap(spot, l.Top);
            if (support != IntPtr.Zero) yield return SitAround(Rand(3, 8));
        }

        IEnumerator Sleep()
        {
            while (support != IntPtr.Zero) yield return HopDown(); // may land on another window first
            yield return WalkTo(RandomSpot(60 * S));
            if (rng.Next(2) == 0) yield return Stretch();
            yield return Nap();
        }

        IEnumerator Nap()
        {
            yield return To(Posture.Sit);
            yield return Blink(500);
            yield return Hold(0.5);
            yield return To(Posture.Lie);
            Asleep = true;
            breath = 0;
            int[] poses = { 0, 1, 5, 6, 7 };
            double end = clock + Rand(50, 130), nextZ = clock + 1.5, nextShift = clock + Rand(8, 20);
            while (clock < end || energy < 0.8 || world.UserIdle > 240)
            {
                if (clock >= nextZ) { Emit(1, 62, 62, Rand(0.7, 1.1)); nextZ = clock + Rand(1.6, 2.6); }
                if (clock >= nextShift)
                {
                    Show(Row.Sleep, poses[rng.Next(poses.Length)], 0.45);
                    nextShift = clock + Rand(8, 22);
                }
                yield return null;
            }
            Asleep = false;
            yield return To(Posture.Stand);
            yield return Stretch();
        }

        IEnumerator Chase()
        {
            int leaps = 0;
            const double reach = 72; // stop beside the pointer, never on top of it
            while (clock < chaseUntil && world.Monitor.Contains(world.Cursor))
            {
                Func<double> beside = () => world.Cursor.X + (X < world.Cursor.X ? -reach : reach) * S;
                double speed = Math.Abs(world.Cursor.X - X) > 260 * S ? RunSpeed : 190;
                if (Math.Abs(beside() - X) > 25 * S)
                    yield return Go(beside, speed, () => clock > chaseUntil);
                if (clock > chaseUntil) break;

                yield return Face(world.Cursor.X < X);
                double up = Y - world.Cursor.Y;
                if (up < 130 * S)
                {
                    yield return Swat(rng.Next(1, 3));
                    if (world.CursorIdle > 2.5) break; // it stopped moving: boring
                }
                else if (up < 480 * S && leaps < 3)
                {
                    leaps++;
                    // Bum wiggle, then spring at it.
                    for (int i = 0; i < 3; i++)
                    {
                        yield return Pose(Row.Jump, 6, 110, 60);
                        yield return Pose(Row.Jump, 1, 90, 60);
                    }
                    double side = world.Cursor.X < X ? -1 : 1;
                    yield return Leap(X + side * 45 * S, Y, Math.Max(40, up / S - 70));
                }
                else
                {
                    // Out of reach: sit and stare at it.
                    yield return To(Posture.Sit);
                    yield return Hold(Rand(0.8, 1.6));
                    yield return Blink(120);
                    if (world.CursorIdle > 2 || leaps >= 3) break;
                }
            }
            chaseUntil = 0;
            energy -= 0.06;
            yield return SitAround(Rand(2, 5));
        }

        // =====================================================================  you

        public void Click()
        {
            clicks.Enqueue(clock);
            while (clicks.Count > 0 && clock - clicks.Peek() > 2.5) clicks.Dequeue();
            if (air) return;
            if (Asleep) { Interrupt("wake", WakeUp()); return; }
            if (clicks.Count >= 4) { clicks.Clear(); Interrupt("flee", Flee()); return; }
            switch (rng.Next(4))
            {
                case 0: Interrupt("swat", React(Swat(2))); break;
                case 1: Interrupt("startled", Startled()); break;
                default: Interrupt("purr", Purr(1.8)); break;
            }
        }

        IEnumerator React(IEnumerator what)
        {
            yield return To(Posture.Sit);
            yield return Face(world.Cursor.X < X);
            yield return what;
            yield return SitAround(Rand(1, 3));
        }

        IEnumerator Startled()
        {
            Emit(2, 30, 118);
            yield return Leap(X, Y, 38);
            yield return SitAround(Rand(1.5, 4));
        }

        IEnumerator WakeUp()
        {
            Emit(2, 45, 85);
            squashV = -2;
            yield return To(Posture.Sit);
            yield return Blink(220);
            yield return Hold(0.3);
            yield return Blink(350);
            yield return Stretch();
        }

        IEnumerator Flee()
        {
            Emit(2, 30, 118);
            yield return HopDown();
            yield return RunTo(X < world.Monitor.Left + world.Monitor.Width / 2 ? MaxX : MinX);
            yield return To(Posture.Sit);
            yield return Face(X > world.Monitor.Left + world.Monitor.Width / 2);
            yield return Pose(Row.Turn, 6, 1200, 120); // sulk
            yield return SitAround(4);
        }

        IEnumerator Purr(double seconds)
        {
            yield return To(Posture.Sit);
            double end = clock + seconds, next = clock;
            Show(Row.Sit, 4, 0.12);
            while (clock < end || clock - lastPet < 0.8)
            {
                if (clock >= next) { Emit(0, Rand(-20, 45), 118, Rand(0.8, 1.15)); next = clock + Rand(0.3, 0.55); }
                yield return null;
            }
            yield return Pose(Row.Sit, 0, 400, 120);
            yield return SitAround(Rand(1, 4));
        }

        /// <summary>Stroking the cat with the cursor (no click needed) makes it purr.</summary>
        void FeelPetting()
        {
            double moved = Math.Abs(world.Cursor.X - lastCursor.X) + Math.Abs(world.Cursor.Y - lastCursor.Y);
            lastCursor = world.Cursor;
            petted = Math.Max(0, petted - 130 * S * dt);
            if (Held || air || !HitTest(world.Cursor)) return;
            petted = Math.Min(petted + moved, 420 * S);
            if (petted < 300 * S || moved == 0) return;
            bool fresh = clock - lastPet > 0.8;
            lastPet = clock;
            if (Asleep) { if (fresh) Emit(0, 40, 75); } // purrs without waking
            else if (Activity != "purr" && Activity != "flee") Interrupt("purr", Purr(1.2));
        }

        public void Grab()
        {
            Held = true;
            air = false;
            support = IntPtr.Zero;
            vx = vy = 0;
            dragTrail.Clear();
            Interrupt("held", Dangle());
        }

        IEnumerator Dangle()
        {
            posture = Posture.Stand;
            while (true)
            {
                yield return Pose(Row.Jump, 5, 420, 120);
                yield return Pose(Row.Jump, 4, 420, 120);
            }
        }

        void Drag()
        {
            X += (world.Cursor.X - X) * Math.Min(1, 28 * dt);
            Y += (Math.Min(world.Cursor.Y + 60 * S, world.Floor) - Y) * Math.Min(1, 28 * dt);
            dragTrail.Enqueue(new PointF((float)X, (float)Y));
            while (dragTrail.Count > 6) dragTrail.Dequeue();
        }

        public void Release()
        {
            if (!Held) return;
            Held = false;
            world.Scan(X, Y);
            double tvx = 0, tvy = 0;
            if (dragTrail.Count > 1 && dt > 0)
            {
                PointF first = dragTrail.Peek();
                double t = (dragTrail.Count - 1) * dt, max = 1500 * S;
                tvx = Math.Max(-max, Math.Min(max, (X - first.X) / t));
                tvy = Math.Max(-max, Math.Min(max, (Y - first.Y) / t));
            }
            Y = Math.Min(Y, world.Floor - 1);
            StartFall();
            passThrough = IntPtr.Zero;
            vx = tvx; vy = tvy;
            if (Math.Abs(vx) > 60 * S) left = vx < 0;
        }

        // menu commands
        public void DoSleep() { if (Ready()) { energy = Math.Min(energy, 0.4); Interrupt("sleep", Sleep()); } }
        public void DoPlay() { if (Ready()) Interrupt("play", Play()); }
        public void DoStretch() { if (Ready()) Interrupt("stretch", Stretch()); }
        public void DoChase() { if (Ready()) { chaseUntil = clock + 14; Interrupt("chase", Chase()); } }
        bool Ready() { return !air && !Held; }

        // =====================================================================  drawing

        public int WindowX { get { return (int)Math.Round(X) - art.Anchor; } }
        public int WindowY { get { return (int)Math.Round(Y) - art.Foot; } }

        public bool HitTest(Point screen)
        {
            // Leave the very bottom of the screen free: it is what summons an auto-hidden taskbar.
            if (screen.Y >= world.Monitor.Bottom - 3) return false;
            return art.IsOpaque(frame, shownLeft, screen.X - WindowX, screen.Y - WindowY);
        }

        /// <summary>Changes whenever the picture does, so an idle cat costs nothing to draw.</summary>
        public long Look()
        {
            if (particles.Count > 0 || Asleep || fade < 1) return (long)(clock * 1e6);
            return frame * 2L + (shownLeft ? 1 : 0) + 1000L * (long)Math.Round(squash * 300);
        }

        public unsafe void Draw(byte* canvas)
        {
            double s = squash;
            if (Asleep) s += 0.018 * (1 - Math.Cos(breath * 2.1)) - 0.018;
            s = Math.Max(-0.2, Math.Min(0.25, s));
            art.Compose(canvas, oldFrame, oldLeft, frame, shownLeft, fade, 1 + s * 0.7, 1 - s);
            foreach (Particle p in particles)
            {
                double a = Math.Min(1, p.Age * 6) * Math.Min(1, (p.Life - p.Age) * 2);
                art.DrawGlyph(canvas, p.Kind, art.Anchor + p.X + Math.Sin(p.Age * 3 + p.Sway) * 5 * S, art.Foot + p.Y, p.Size, a);
            }
        }
    }
}
