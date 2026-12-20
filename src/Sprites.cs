using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace DesktopCat
{
    /// <summary>Rows of the atlas produced by tools/ExtractSprites.cs.</summary>
    enum Row { Sit, Walk, Run, Turn, Sleep, Jump, Play, Stretch }

    /// <summary>The atlas, pre-scaled to one on-screen size, plus the software compositor.</summary>
    class SpriteSet
    {
        const int CellW = 224, CellH = 168, AnchorX = 112, FootY = 160, Cols = 9, RowCount = 8;
        const int Headroom = 48; // space above the cat for hearts and Zzz

        public readonly double Scale;
        public readonly int W, H;        // canvas size
        public readonly int Anchor;      // canvas x of the cat's centre line
        public readonly int Foot;        // canvas y of the ground
        readonly int frameH, top;
        readonly byte[][] frames = new byte[Cols * RowCount][]; // premultiplied BGRA

        public SpriteSet(Stream atlasPng, double scale)
        {
            Scale = scale;
            Anchor = (int)Math.Round(AnchorX * scale);
            W = Anchor * 2;
            frameH = (int)Math.Round(CellH * scale);
            top = (int)Math.Round(Headroom * scale);
            H = frameH + top;
            Foot = top + (int)Math.Round(FootY * scale);

            using (var atlas = new Bitmap(atlasPng))
            using (var cell = new Bitmap(W, frameH, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(cell))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingMode = CompositingMode.SourceCopy;
                for (int i = 0; i < frames.Length; i++)
                {
                    g.Clear(Color.Transparent);
                    g.DrawImage(atlas, new Rectangle(0, 0, W, frameH),
                        new Rectangle(i % Cols * CellW, i / Cols * CellH, CellW, CellH), GraphicsUnit.Pixel);
                    var data = cell.LockBits(new Rectangle(0, 0, W, frameH), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                    frames[i] = new byte[W * frameH * 4];
                    Marshal.Copy(data.Scan0, frames[i], 0, frames[i].Length);
                    cell.UnlockBits(data);
                }
            }
        }

        public static int Id(Row row, int frame) { return (int)row * Cols + frame; }

        public bool IsOpaque(int id, bool flip, int x, int y)
        {
            y -= top;
            if (x < 0 || y < 0 || x >= W || y >= frameH) return false;
            return frames[id][(y * W + (flip ? W - 1 - x : x)) * 4 + 3] > 100;
        }

        /// <summary>Draws frame a cross-faded towards frame b, stretched around the feet by (sx, sy).</summary>
        public unsafe void Compose(byte* dst, int a, bool flipA, int b, bool flipB, double mix, double sx, double sy)
        {
            int total = W * H;
            uint* clear = (uint*)dst;
            for (int i = 0; i < total; i++) clear[i] = 0;

            int m = (int)(Math.Max(0, Math.Min(1, mix)) * 256);
            bool plain = Math.Abs(sx - 1) < 0.002 && Math.Abs(sy - 1) < 0.002;
            fixed (byte* pa = frames[a], pb = frames[b])
            {
                for (int y = 0; y < H; y++)
                {
                    if (plain)
                    {
                        int fy = y - top;
                        if (fy < 0) continue;
                        byte* d = dst + y * W * 4;
                        for (int x = 0; x < W; x++, d += 4)
                        {
                            byte* qb = pb + (fy * W + (flipB ? W - 1 - x : x)) * 4;
                            if (m >= 256) { *(uint*)d = *(uint*)qb; continue; }
                            byte* qa = pa + (fy * W + (flipA ? W - 1 - x : x)) * 4;
                            for (int c = 0; c < 4; c++) d[c] = (byte)((qa[c] * (256 - m) + qb[c] * m) >> 8);
                        }
                        continue;
                    }

                    double v = Foot + (y + 0.5 - Foot) / sy - 0.5 - top;
                    int y0 = (int)Math.Floor(v);
                    if (y0 < 0 || y0 + 1 >= frameH) continue;
                    int wy = (int)((v - y0) * 256);
                    for (int x = 0; x < W; x++)
                    {
                        double u = Anchor + (x + 0.5 - Anchor) / sx - 0.5;
                        int x0 = (int)Math.Floor(u);
                        if (x0 < 0 || x0 + 1 >= W) continue;
                        int wx = (int)((u - x0) * 256);
                        byte* d = dst + (y * W + x) * 4;
                        for (int c = 0; c < 4; c++)
                        {
                            int vb = Sample(pb, flipB, x0, y0, wx, wy, c);
                            d[c] = (byte)(m >= 256 ? vb : (Sample(pa, flipA, x0, y0, wx, wy, c) * (256 - m) + vb * m) >> 8);
                        }
                    }
                }
            }
        }

        unsafe int Sample(byte* f, bool flip, int x, int y, int wx, int wy, int c)
        {
            int l = flip ? W - 1 - x : x, r = flip ? l - 1 : l + 1;
            byte* p0 = f + y * W * 4 + c, p1 = p0 + W * 4;
            int t = p0[l * 4] * (256 - wx) + p0[r * 4] * wx;
            int b = p1[l * 4] * (256 - wx) + p1[r * 4] * wx;
            return (t * (256 - wy) + b * wy) >> 16;
        }

        // ---- little pixel-art symbols that float above the cat ----

        static readonly string[][] Glyphs =
        {
            new[] { ".##.##.", "#oo#oo#", "#ooooo#", "#ooooo#", ".#ooo#.", "..#o#..", "...#..." },      // heart
            new[] { "#######", "#ooooo#", "####oo#", ".#oo##.", "#oo####", "#ooooo#", "#######" },      // Z
            new[] { ".####.", ".#oo#.", ".#oo#.", ".#oo#.", ".####.", ".#oo#.", ".####." },             // !
        };
        static readonly int[] GlyphRgb = { 0xFF5C7A, 0xE8F1FF, 0xFFD23F };

        public unsafe void DrawGlyph(byte* dst, int kind, double cx, double cy, double size, double alpha)
        {
            string[] g = Glyphs[kind];
            int px = Math.Max(1, (int)Math.Round(2.6 * Scale * size));
            int left = (int)Math.Round(cx - g[0].Length * px / 2.0), upper = (int)Math.Round(cy - g.Length * px / 2.0);
            for (int y = 0; y < g.Length * px; y++)
                for (int x = 0; x < g[0].Length * px; x++)
                {
                    char ch = g[y / px][x / px];
                    int tx = left + x, ty = upper + y;
                    if (ch == '.' || tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
                    int rgb = ch == '#' ? 0x2A1A14 : GlyphRgb[kind];
                    byte* d = dst + (ty * W + tx) * 4;
                    for (int c = 0; c < 3; c++)
                        d[c] = (byte)(((rgb >> (8 * c)) & 255) * alpha + d[c] * (1 - alpha));
                    d[3] = (byte)(255 * alpha + d[3] * (1 - alpha));
                }
        }
    }
}
