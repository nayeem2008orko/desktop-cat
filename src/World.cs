using System;
using System.Collections.Generic;
using System.Drawing;

namespace DesktopCat
{
    /// <summary>A visible stretch of a window's top edge the cat can stand on.</summary>
    struct Ledge
    {
        public IntPtr Hwnd;
        public int Left, Right, Top;
    }

    /// <summary>Everything the cat can sense about the computer. Abstract so behaviour can be simulated in tests.</summary>
    abstract class World
    {
        public Rectangle Monitor;                          // monitor the cat is on
        public readonly List<Ledge> Ledges = new List<Ledge>();
        public Point Cursor;
        public double CursorIdle;                          // seconds since the mouse last moved
        public double UserIdle;                            // seconds since any input

        public abstract int Floor { get; }                 // top of the taskbar, or the bottom of the screen
        public abstract void Scan(double x, double y);     // slow: monitors and windows
        public abstract void Poll(double dt);              // fast: cursor
        public abstract bool TryGetWindow(IntPtr hwnd, out Rectangle bounds);
    }

    class DesktopWorld : World
    {
        readonly IntPtr self;
        IntPtr taskbar;

        public DesktopWorld(IntPtr self) { this.self = self; }

        public override int Floor
        {
            get
            {
                // Read live so the cat rides an auto-hiding taskbar up and down.
                Native.RECT r;
                if (taskbar != IntPtr.Zero && Native.IsWindowVisible(taskbar) && Native.GetWindowRect(taskbar, out r)
                    && r.Right - r.Left > r.Bottom - r.Top
                    && r.Top > Monitor.Top + Monitor.Height / 2 && r.Top < Monitor.Bottom - 4)
                    return r.Top;
                return Monitor.Bottom;
            }
        }

        public override void Poll(double dt)
        {
            Native.POINT p;
            if (Native.GetCursorPos(out p))
            {
                var now = new Point(p.X, p.Y);
                CursorIdle = now == Cursor ? CursorIdle + dt : 0;
                Cursor = now;
            }
            var info = new Native.LASTINPUTINFO { cbSize = 8 };
            if (Native.GetLastInputInfo(ref info)) UserIdle = unchecked((uint)Environment.TickCount - info.dwTime) / 1000.0;
        }

        public override bool TryGetWindow(IntPtr hwnd, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            Native.RECT r;
            if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out r, 16) != 0) return false;
            bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            return true;
        }

        public override void Scan(double x, double y)
        {
            IntPtr mon = Native.MonitorFromPoint(new Native.POINT { X = (int)x, Y = (int)y - 1 }, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFO { cbSize = 40 };
            if (Native.GetMonitorInfo(mon, ref mi))
                Monitor = Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);

            taskbar = IntPtr.Zero;
            foreach (string cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
                for (IntPtr h = Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, cls, null); h != IntPtr.Zero;
                     h = Native.FindWindowEx(IntPtr.Zero, h, cls, null))
                    if (Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST) == mon) taskbar = h;

            Ledges.Clear();
            var above = new List<Rectangle>(); // windows higher in z-order hide the edges behind them
            Native.EnumWindows(delegate(IntPtr h, IntPtr _)
            {
                Rectangle r;
                if (h == self || !Native.IsWindowVisible(h) || Native.GetWindowTextLength(h) == 0) return true;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                if ((ex & (Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW)) != 0) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                if (!TryGetWindow(h, out r) || r.Width < 150 || r.Height < 60) return true;
                if (r.IntersectsWith(Monitor)) AddVisibleEdges(h, r, above);
                above.Add(r);
                return true;
            }, IntPtr.Zero);
        }

        void AddVisibleEdges(IntPtr h, Rectangle r, List<Rectangle> above)
        {
            int left = Math.Max(r.Left, Monitor.Left), right = Math.Min(r.Right, Monitor.Right);
            var spans = new List<int[]> { new[] { left, right } };
            foreach (Rectangle o in above)
            {
                if (r.Top < o.Top || r.Top >= o.Bottom) continue;
                var next = new List<int[]>();
                foreach (int[] s in spans)
                {
                    if (o.Right <= s[0] || o.Left >= s[1]) { next.Add(s); continue; }
                    if (o.Left > s[0]) next.Add(new[] { s[0], o.Left });
                    if (o.Right < s[1]) next.Add(new[] { o.Right, s[1] });
                }
                spans = next;
            }
            foreach (int[] s in spans)
                if (s[1] - s[0] > 40) Ledges.Add(new Ledge { Hwnd = h, Left = s[0], Right = s[1], Top = r.Top });
        }
    }
}
