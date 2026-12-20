// Turns the raw sprite sheet into a clean, uniformly aligned atlas.
//   ExtractSprites.exe <sheet.png> <atlas.png> [contact-sheet.png]
//
// Atlas layout: one row per animation, cells of CellW x CellH. In every cell the cat faces RIGHT and
// stands with its feet on FootY, horizontally registered so that consecutive frames do not jitter.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

static class ExtractSprites
{
    const int CellW = 224, CellH = 168, AnchorX = 112, FootY = 160, Cols = 9;

    enum Align { Head, Whole, Feet, Centre }

    class RowSpec
    {
        public string Name; public int Y0, Y1, Count; public double Scale; public Align How; public int[] FlipFrames;
    }

    // Front-facing sitting cats are drawn noticeably larger than the side-view ones, so they are scaled down.
    static readonly RowSpec[] Rows =
    {
        new RowSpec { Name = "sit",     Y0 = 0,   Y1 = 157,  Count = 8, Scale = 0.88, How = Align.Whole,  FlipFrames = new[]{0,1,2,3,4,5,6,7} },
        new RowSpec { Name = "walk",    Y0 = 157, Y1 = 296,  Count = 9, Scale = 1.00, How = Align.Head,   FlipFrames = new int[0] },
        new RowSpec { Name = "run",     Y0 = 296, Y1 = 425,  Count = 8, Scale = 1.00, How = Align.Head,   FlipFrames = new int[0] },
        new RowSpec { Name = "turn",    Y0 = 425, Y1 = 575,  Count = 7, Scale = 0.91, How = Align.Centre, FlipFrames = new int[0] },
        new RowSpec { Name = "sleep",   Y0 = 575, Y1 = 665,  Count = 8, Scale = 0.95, How = Align.Whole,  FlipFrames = new[]{0,1,2,3,4,5,6,7} },
        new RowSpec { Name = "jump",    Y0 = 665, Y1 = 791,  Count = 8, Scale = 1.00, How = Align.Centre, FlipFrames = new int[0] },
        new RowSpec { Name = "play",    Y0 = 791, Y1 = 915,  Count = 8, Scale = 1.00, How = Align.Feet,   FlipFrames = new[]{0,2,4,5,6} },
        new RowSpec { Name = "stretch", Y0 = 915, Y1 = 1024, Count = 8, Scale = 1.00, How = Align.Feet,   FlipFrames = new[]{0} },
    };

    // Grey smudges baked into the mid-air leap frame (sheet coordinates).
    static readonly Rectangle[] Smudges =
    {
        new Rectangle(677, 692, 12, 12), new Rectangle(675, 704, 12, 11), new Rectangle(688, 706, 13, 11)
    };

    class Img
    {
        public int W, H; public float[] P; // premultiplied BGRA, 0..255
        public Img(int w, int h) { W = w; H = h; P = new float[w * h * 4]; }
        public float A(int x, int y) { return x < 0 || y < 0 || x >= W || y >= H ? 0 : P[(y * W + x) * 4 + 3]; }
    }

    static int Main(string[] args)
    {
        int sw, sh;
        byte[] sheet = Load(args[0], out sw, out sh);
        Repair(sheet, sw);

        int[] label = new int[sw * sh];
        var blobs = FindBlobs(sheet, sw, sh, label);
        var atlas = new Img(CellW * Cols, CellH * Rows.Length);

        for (int r = 0; r < Rows.Length; r++)
        {
            RowSpec spec = Rows[r];
            var row = blobs.Where(b => b.Box.Top + b.Box.Height / 2 >= spec.Y0 && b.Box.Top + b.Box.Height / 2 < spec.Y1)
                           .OrderBy(b => b.Box.Left).ToList();
            if (row.Count != spec.Count)
            {
                Console.Error.WriteLine("Row '{0}': expected {1} frames but found {2}", spec.Name, spec.Count, row.Count);
                return 1;
            }

            Img reference = null;
            for (int f = 0; f < row.Count; f++)
            {
                Img cut = Cut(sheet, sw, sh, label, row[f], spec.FlipFrames.Contains(f));
                if (spec.Scale != 1) cut = Resize(cut, spec.Scale);
                Img cell = Place(cut, spec.How, ref reference);
                for (int y = 0; y < CellH; y++)
                    Array.Copy(cell.P, y * CellW * 4, atlas.P, ((r * CellH + y) * atlas.W + f * CellW) * 4, CellW * 4);
            }
            Console.WriteLine("{0,-8} {1} frames", spec.Name, row.Count);
        }

        Save(atlas, args[1], false);
        if (args.Length > 2) Save(atlas, args[2], true);
        if (args.Length > 3) SaveIcon(args[1], args[3]);
        return 0;
    }

    // Application / tray icon: the face from the first sitting frame.
    static void SaveIcon(string atlasPath, string icoPath)
    {
        int[] sizes = { 16, 20, 24, 32, 48, 256 };
        var images = new List<byte[]>();
        using (var atlas = new Bitmap(atlasPath))
            foreach (int n in sizes)
                using (var bmp = new Bitmap(n, n, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                using (var ms = new System.IO.MemoryStream())
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(atlas, new Rectangle(0, 0, n, n), new Rectangle(88, 34, 68, 68), GraphicsUnit.Pixel);
                    bmp.Save(ms, ImageFormat.Png);
                    images.Add(ms.ToArray());
                }
        using (var w = new System.IO.BinaryWriter(System.IO.File.Create(icoPath)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0); // 256 is stored as 0
                w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (byte[] img in images) w.Write(img);
        }
    }

    static void Repair(byte[] s, int w)
    {
        foreach (Rectangle r in Smudges)
        {
            var bad = new HashSet<int>();
            for (int y = r.Top; y < r.Bottom; y++)
                for (int x = r.Left; x < r.Right; x++)
                {
                    int i = (y * w + x) * 4;
                    if (s[i + 2] - s[i] < 85) bad.Add(y * w + x); // ginger fur always has far more red than blue
                }
            while (bad.Count > 0)
            {
                var done = new Dictionary<int, int[]>();
                foreach (int p in bad)
                {
                    int n = 0, b = 0, g = 0, rr = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int q = p + dy * w + dx;
                            if (bad.Contains(q) || s[q * 4 + 2] < 120) continue;
                            b += s[q * 4]; g += s[q * 4 + 1]; rr += s[q * 4 + 2]; n++;
                        }
                    if (n > 0) done[p] = new[] { b / n, g / n, rr / n };
                }
                if (done.Count == 0) break;
                foreach (var kv in done)
                {
                    for (int c = 0; c < 3; c++) s[kv.Key * 4 + c] = (byte)kv.Value[c];
                    bad.Remove(kv.Key);
                }
            }
        }
    }

    class Blob { public int Id, Area; public Rectangle Box; }

    static List<Blob> FindBlobs(byte[] s, int w, int h, int[] label)
    {
        var result = new List<Blob>();
        var stack = new Stack<int>();
        int id = 0;
        for (int start = 0; start < w * h; start++)
        {
            if (label[start] != 0 || s[start * 4 + 3] < 128) continue;
            id++;
            int x0 = w, y0 = h, x1 = 0, y1 = 0, area = 0;
            label[start] = id; stack.Push(start);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), x = p % w, y = p / w;
                area++;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int q = ny * w + nx;
                        if (label[q] == 0 && s[q * 4 + 3] >= 128) { label[q] = id; stack.Push(q); }
                    }
            }
            if (area > 2000) result.Add(new Blob { Id = id, Area = area, Box = Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1) });
        }
        return result;
    }

    static Img Cut(byte[] s, int w, int h, int[] label, Blob b, bool flip)
    {
        const int pad = 2;
        var img = new Img(b.Box.Width + pad * 2, b.Box.Height + pad * 2);
        for (int y = 0; y < img.H; y++)
            for (int x = 0; x < img.W; x++)
            {
                int sx = b.Box.Left - pad + x, sy = b.Box.Top - pad + y;
                if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                int q = sy * w + sx;
                if (label[q] != 0 && label[q] != b.Id) continue;
                // The sheet has a soft glow around each cat; keep only the steep edge of it.
                float a = Math.Max(0, Math.Min(1, (s[q * 4 + 3] - 120) / 100f));
                int d = (y * img.W + (flip ? img.W - 1 - x : x)) * 4;
                for (int c = 0; c < 3; c++) img.P[d + c] = s[q * 4 + c] * a;
                img.P[d + 3] = 255 * a;
            }
        return img;
    }

    // Area-averaging shrink (scales are always <= 1).
    static Img Resize(Img src, double k)
    {
        var dst = new Img((int)Math.Ceiling(src.W * k), (int)Math.Ceiling(src.H * k));
        for (int y = 0; y < dst.H; y++)
            for (int x = 0; x < dst.W; x++)
            {
                double l = x / k, r = (x + 1) / k, t = y / k, b = (y + 1) / k;
                for (int sy = (int)t; sy < b && sy < src.H; sy++)
                    for (int sx = (int)l; sx < r && sx < src.W; sx++)
                    {
                        double cover = (Math.Min(r, sx + 1) - Math.Max(l, sx)) * (Math.Min(b, sy + 1) - Math.Max(t, sy)) * k * k;
                        for (int c = 0; c < 4; c++)
                            dst.P[(y * dst.W + x) * 4 + c] += (float)(src.P[(sy * src.W + sx) * 4 + c] * cover);
                    }
            }
        return dst;
    }

    static Img Place(Img cut, Align how, ref Img reference)
    {
        int bottom = 0; double mass = 0, mx = 0;
        for (int y = 0; y < cut.H; y++)
            for (int x = 0; x < cut.W; x++)
            {
                float a = cut.A(x, y);
                if (a > 128) bottom = y;
                mass += a; mx += a * x;
            }
        int oy = FootY - 1 - bottom;
        int ox = (int)Math.Round(AnchorX - mx / mass);

        // Register against the first frame by sliding until the stable part of the body overlaps best.
        if (reference != null && how != Align.Centre)
        {
            int y0 = 0, y1 = CellH;
            if (how == Align.Head) y1 = FootY - 55;
            if (how == Align.Feet) y0 = FootY - 45;
            double best = double.MaxValue; int bestOx = ox;
            for (int t = ox - 30; t <= ox + 30; t++)
            {
                double err = 0;
                for (int y = y0; y < y1; y += 2)
                    for (int x = 0; x < CellW; x += 2)
                    {
                        int cx = x - t, cy = y - oy;
                        bool inside = cx >= 0 && cy >= 0 && cx < cut.W && cy < cut.H;
                        for (int c = 0; c < 4; c++)
                        {
                            double d = (inside ? cut.P[(cy * cut.W + cx) * 4 + c] : 0) - reference.P[(y * CellW + x) * 4 + c];
                            err += d * d;
                        }
                    }
                if (err < best) { best = err; bestOx = t; }
            }
            ox = bestOx;
        }

        var cell = new Img(CellW, CellH);
        for (int y = 0; y < cut.H; y++)
            for (int x = 0; x < cut.W; x++)
            {
                if (cut.A(x, y) == 0) continue;
                int dx = x + ox, dy = y + oy;
                if (dx < 0 || dy < 0 || dx >= CellW || dy >= CellH) throw new Exception("Frame does not fit its cell");
                Array.Copy(cut.P, (y * cut.W + x) * 4, cell.P, (dy * CellW + dx) * 4, 4);
            }
        if (reference == null) reference = cell;
        return cell;
    }

    static byte[] Load(string path, out int w, out int h)
    {
        using (var bmp = new Bitmap(path))
        {
            w = bmp.Width; h = bmp.Height;
            var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var buf = new byte[w * h * 4];
            Marshal.Copy(d.Scan0, buf, 0, buf.Length);
            bmp.UnlockBits(d);
            return buf;
        }
    }

    static void Save(Img img, string path, bool debug)
    {
        var buf = new byte[img.W * img.H * 4];
        for (int i = 0; i < img.W * img.H; i++)
        {
            float a = img.P[i * 4 + 3];
            if (debug)
            {
                int x = i % img.W, y = i / img.W;
                bool grid = x % CellW == 0 || y % CellH == 0 || x % CellW == AnchorX || y % CellH == FootY;
                float[] bg = grid ? new float[] { 255, 220, 120 } : new float[] { 190, 110, 60 };
                for (int c = 0; c < 3; c++) buf[i * 4 + c] = (byte)(img.P[i * 4 + c] + bg[c] * (255 - a) / 255);
                buf[i * 4 + 3] = 255;
                continue;
            }
            if (a < 0.5f) continue;
            for (int c = 0; c < 3; c++) buf[i * 4 + c] = (byte)Math.Min(255, Math.Round(img.P[i * 4 + c] * 255 / a));
            buf[i * 4 + 3] = (byte)Math.Round(a);
        }
        using (var bmp = new Bitmap(img.W, img.H, PixelFormat.Format32bppArgb))
        {
            var d = bmp.LockBits(new Rectangle(0, 0, img.W, img.H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(buf, 0, d.Scan0, buf.Length);
            bmp.UnlockBits(d);
            bmp.Save(path, ImageFormat.Png);
        }
    }
}
