using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;

namespace PointKey
{
    // The sample includes a changing shortcut and a frame. Only x=4..46,
    // y=1..30 of its 55x49 pixels are evidence for the fishing skill.
    internal sealed class IconFinder
    {
        private readonly SquareFinder square;
        public bool SquareMatch { get; private set; }
        private const int MinWidth = 27, MaxWidth = 83;
        private readonly int[,] source = new int[47, 31];
        private readonly Pattern[] coarse;
        private readonly Pattern[,] fine = new Pattern[MaxWidth + 1, 3];
        public bool Ambiguous { get; private set; }

        private struct Pixel
        {
            public int X, Y, R, G, B, Nearest;
        }

        private sealed class Pattern
        {
            public int W, H, Ax, Ay;
            public Pixel[] Pixels;
        }

        private struct Candidate
        {
            public int X, Y, W;
            public double Error;
        }

        public IconFinder(Bitmap sample)
        {
            if (sample == null || sample.Width != 55 || sample.Height != 49)
                throw new ArgumentException("낚시 아이콘 기준 이미지를 확인해 주세요.");
            for (int y = 1; y <= 30; ++y)
                for (int x = 4; x <= 46; ++x)
                    source[x, y] = sample.GetPixel(x, y).ToArgb();
            var list = new List<Pattern>();
            for (int w = MinWidth; w <= MaxWidth; ++w)
            {
                int h = (w * 49 + 27) / 55;
                // Keep the original scales (41, 44, ...) and cover half-size HUDs.
                if (w == MinWidth || w % 3 == 2 || w == 55)
                    list.Add(Build(w, h, true));
                for (int dy = -1; dy <= 1; ++dy)
                    fine[w, dy + 1] = Build(w, h + dy, false);
            }
            coarse = list.ToArray();
            using (var b = Samples.SkillSquare()) square = new SquareFinder(b);
        }

        // Map pixel centers, not edges. Bilinear sampling at each possible
        // target size preserves subpixel phase when inferring the OCR rectangle.
        private Pattern Build(int w, int h, bool sparse)
        {
            var p = new Pattern { W = w, H = h, Ax = 29 * w / 110, Ay = 29 * h / 98 };
            var list = new List<Pixel>();
            int step = sparse ? (w < 41 ? 4 : 6) : 2;
            for (int y = 2; y < h; y += step)
            {
                double sy = (y + 0.5) * 49 / h - 0.5;
                if (sy < 1 || sy > 30) continue;
                int j = Math.Min(29, (int)sy);
                for (int x = (int)Math.Ceiling(4.5 * w / 55 - 0.5); x < w; x += step)
                {
                    double sx = (x + 0.5) * 55 / w - 0.5;
                    if (sx < 4 || sx > 46) continue;
                    int i = Math.Min(45, (int)sx);
                    list.Add(new Pixel { X = x, Y = y,
                        R = Interpolate(i, j, sx - i, sy - j, 16),
                        G = Interpolate(i, j, sx - i, sy - j, 8),
                        B = Interpolate(i, j, sx - i, sy - j, 0),
                        Nearest = source[(int)(sx + 0.5), (int)(sy + 0.5)] });
                }
            }
            p.Pixels = list.ToArray();
            return p;
        }

        private int Interpolate(int x, int y, double u, double v, int shift)
        {
            double a = (source[x, y] >> shift & 255) * (1 - u) + (source[x + 1, y] >> shift & 255) * u;
            double b = (source[x, y + 1] >> shift & 255) * (1 - u) + (source[x + 1, y + 1] >> shift & 255) * u;
            return (int)(a * (1 - v) + b * v + 0.5);
        }

        private static int Warmth(int c) { return (c >> 16 & 255) - (c & 255); }

        private static unsafe double Error(int* top, int pitch, Pattern pattern, bool nearest = false)
        {
            int bias = 0, squared = 0;
            foreach (Pixel p in pattern.Pixels)
            {
                int c = top[p.Y * pitch + p.X];
                int r = (c >> 16 & 255) - p.R, g = (c >> 8 & 255) - p.G, b = (c & 255) - p.B;
                if (nearest)
                {
                    r = (c >> 16 & 255) - (p.Nearest >> 16 & 255);
                    g = (c >> 8 & 255) - (p.Nearest >> 8 & 255);
                    b = (c & 255) - (p.Nearest & 255);
                }
                squared += r * r + g * g + b * b;
                bias += r + g + b;
            }
            double count = 3 * pattern.Pixels.Length;
            // Discount a uniform brightness shift without losing chromatic detail.
            double mean = bias / count;
            return squared / count - 0.9 * mean * mean;
        }

        // Keep only the strongest coarse alignment in each patch, so one
        // icon cannot crowd out a second one at a different location.
        private static void Keep(List<Candidate> list, Candidate c)
        {
            int worst = 0;
            for (int i = 0; i < list.Count; ++i)
            {
                Candidate old = list[i];
                if (Math.Abs(c.X - old.X) <= 9 && Math.Abs(c.Y - old.Y) <= 9)
                {
                    if (c.Error < old.Error) list[i] = c;
                    return;
                }
                if (old.Error > list[worst].Error) worst = i;
            }
            if (list.Count < 12) list.Add(c);
            else if (c.Error < list[worst].Error) list[worst] = c;
        }

        private unsafe List<Candidate> Candidates(int* data, int pitch, int width, int height)
        {
            var list = new List<Candidate>();
            // Gold cap, flanked by blue, with the lower amber cylinder below it.
            for (int y = 6; y < height - 15; ++y)
            {
                int* row = data + y * pitch;
                for (int x = 6; x < width - 18; ++x)
                {
                    int c = row[x];
                    if (Warmth(c) < 62 || (c >> 8 & 255) < 100 || (c >> 8 & 255) - (c & 255) < 27) continue;
                    int rg = (c >> 16 & 255) - (c >> 8 & 255);
                    if (rg < -20 || rg > 85) continue;
                    // On a 27 px icon the old left probes land on or beyond the border.
                    if (Warmth(row[x - 6]) > -35 && (x < 9 || Warmth(row[x - 9]) > -35)
                        && Warmth(row[x - 4]) > -35) continue;
                    if (Warmth(row[x + 13]) > -30 && (x + 20 >= width || Warmth(row[x + 20]) > -30)) continue;
                    if (Warmth(row[x - 6 * pitch]) > -12 && (y < 9 || Warmth(row[x - 9 * pitch]) > -12)) continue;
                    foreach (Pattern p in coarse)
                    {
                        int left = x - p.Ax, top = y - p.Ay;
                        if (left < 0 || top < 0 || left + p.W > width || top + p.H > height) continue;
                        int* start = data + top * pitch + left;
                        if (Warmth(start[(p.H * 51 / 98) * pitch + p.W * 41 / 110]) < 16 ||
                            Warmth(start[(p.H * 49 / 98) * pitch + p.W * 17 / 110]) > -32 ||
                            Warmth(start[(p.H * 23 / 98) * pitch + p.W * 65 / 110]) > -20) continue;
                        double error = Error(start, pitch, p);
                        if (error < 32 * 32) Keep(list, new Candidate { X = x, Y = y, W = p.W, Error = error });
                    }
                }
            }
            return list;
        }

        // Both references can match one slot. Distinct slots are ambiguous.
        public bool TryFind(Bitmap frame, out Rectangle icon)
        {
            SquareMatch = false;
            Rectangle wide, tile;
            bool hasWide = FindLegacy(frame, out wide);
            bool hasTile = square.Find(frame, out tile);
            icon = Rectangle.Empty;
            if (Ambiguous || square.Ambiguous || (hasWide && hasTile &&
                (Math.Abs(wide.X+wide.Width/2 - tile.X-tile.Width/2)>10 ||
                 Math.Abs(wide.Y+wide.Height/2 - tile.Y-tile.Height/2)>10)))
            {
                Ambiguous = true;
                return false;
            }
            if (hasWide && (!hasTile || WideError <= square.MatchError))
            {
                icon = wide; return true;
            }
            if (!hasTile) return false;
            SquareMatch = true;
            icon = tile;
            return true;
        }

        private double WideError;
        private unsafe bool FindLegacy(Bitmap frame, out Rectangle icon)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            Ambiguous = false;
            icon = Rectangle.Empty;
            int w = frame.Width, h = frame.Height;
            if (w < MinWidth || h < 23) return false;
            PixelFormat format = frame.PixelFormat == PixelFormat.Format32bppRgb
                ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
            BitmapData data = frame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, format);
            try
            {
                int* ptr = (int*)data.Scan0;
                int pitch = data.Stride / 4;
                double best = 21 * 21;
                foreach (Candidate c in Candidates(ptr, pitch, w, h))
                {
                    for (int width = Math.Max(MinWidth, c.W - 4); width <= Math.Min(MaxWidth, c.W + 4); ++width)
                    for (int dh = 0; dh < 3; ++dh)
                    {
                        Pattern p = fine[width, dh];
                        int x0 = c.X - p.Ax, y0 = c.Y - p.Ay;
                        for (int y = Math.Max(0, y0 - 2); y <= Math.Min(h - p.H, y0 + 2); ++y)
                        for (int x = Math.Max(0, x0 - 2); x <= Math.Min(w - p.W, x0 + 2); ++x)
                        {
                            int* start = ptr + y * pitch + x;
                            double error = Error(start, pitch, p);
                            if (error < 25 * 25) error = Math.Min(error, Error(start, pitch, p, true));
                            if (error >= 21 * 21) continue;
                            if (!icon.IsEmpty && (Math.Abs(icon.X - x) > 14 || Math.Abs(icon.Y - y) > 14))
                            {
                                Ambiguous = true;
                                icon = Rectangle.Empty;
                                return false;
                            }
                            if (error >= best) continue;
                            WideError = best = error;
                            icon = new Rectangle(x, y, p.W, p.H);
                        }
                    }
                }
                return !icon.IsEmpty;
            }
            finally { frame.UnlockBits(data); }
        }
    }
}

