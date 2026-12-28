using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;

namespace PointKey
{
    // The square fishing artwork may be cropped or have a shortcut overlaid.
    // Use only the interior above the key, then reconstruct the full square.
    internal sealed class SquareFinder
    {
        private const int Min = 30, Max = 132;
        private const double Limit = 23 * 23;
        private readonly int[,] reference = new int[82, 82];
        private readonly List<Pattern> rough = new List<Pattern>();
        private readonly Pattern[,] detail = new Pattern[Max + 1, 3];
        public bool Ambiguous { get; private set; }
        public double MatchError { get; private set; }

        private struct Probe
        {
            public int X, Y, Color, Nearest;
        }

        private sealed class Pattern
        {
            public int W, H, Ax, Ay;
            public Probe[] Probes;
        }

        private struct Candidate
        {
            public int X, Y, Width;
            public double Error;
        }

        public SquareFinder(Bitmap sample)
        {
            if (sample == null || sample.Size != new Size(82, 82))
                throw new ArgumentException("정사각형 낚시 아이콘 기준 이미지를 확인해 주세요.");
            for (int y = 0; y < 82; ++y)
                for (int x = 0; x < 82; ++x)
                    reference[x, y] = sample.GetPixel(x, y).ToArgb();
            for (int w = Min; w <= Max; ++w)
            {
                if ((w - Min) % 4 == 0 || w == Max) rough.Add(Build(w, w, true));
                for (int h = w - 1; h <= w + 1; ++h)
                    detail[w, h - w + 1] = Build(w, h, false);
            }
        }

        // Estimate the colors an application produces at each scale using
        // both interpolated and nearest-neighbor pixel-center sampling.
        private Pattern Build(int w, int h, bool sparse)
        {
            var p = new Pattern { W = w, H = h, Ax = 45 * w / 164, Ay = 47 * h / 164 };
            var probes = new List<Probe>();
            int nx = sparse ? 8 : 25, ny = sparse ? 6 : 18;
            for (int row = 0; row < ny; ++row)
            for (int col = 0; col < nx; ++col)
            {
                int x = (6 + 69 * col / (nx - 1)) * w / 82;
                int y = (5 + 48 * row / (ny - 1)) * h / 82;
                double sx = (x + 0.5) * 82 / w - 0.5, sy = (y + 0.5) * 82 / h - 0.5;
                int i = (int)sx, j = (int)sy;
                double u = sx - i, v = sy - j;
                int color = 0;
                for (int shift = 0; shift <= 16; shift += 8)
                {
                    double a = (reference[i, j] >> shift & 255) * (1-u) + (reference[i+1, j] >> shift & 255) * u;
                    double b = (reference[i, j+1] >> shift & 255) * (1-u) + (reference[i+1, j+1] >> shift & 255) * u;
                    color |= (int)(a * (1-v) + b * v + 0.5) << shift;
                }
                probes.Add(new Probe { X = x, Y = y, Color = color, Nearest = reference[(int)(sx+0.5), (int)(sy+0.5)] });
            }
            p.Probes = probes.ToArray();
            return p;
        }

        private static int Warm(int color) { return (color >> 16 & 255) - (color & 255); }

        private static bool Amber(int color)
        {
            int r = color >> 16 & 255, g = color >> 8 & 255, b = color & 255;
            return r - b > 25 && g - b > 12 && r - g >= -26 && r - g <= 86;
        }

        private static unsafe double Error(int* start, int pitch, Pattern pattern, bool nearest)
        {
            int bias = 0, squared = 0;
            foreach (Probe p in pattern.Probes)
            {
                int a = start[p.Y * pitch + p.X], b = nearest ? p.Nearest : p.Color;
                int r = (a >> 16 & 255) - (b >> 16 & 255), g = (a >> 8 & 255) - (b >> 8 & 255);
                int blue = (a & 255) - (b & 255);
                bias += r + g + blue;
                squared += r * r + g * g + blue * blue;
            }
            double count = 3 * pattern.Probes.Length, shift = bias / count;
            return squared / count - 0.94 * shift * shift;
        }

        private static void Keep(List<Candidate> list, Candidate hit)
        {
            int worst = 0;
            for (int i = 0; i < list.Count; ++i)
            {
                Candidate old = list[i];
                if (Math.Abs(old.X-hit.X) <= 12 && Math.Abs(old.Y-hit.Y) <= 12)
                {
                    if (hit.Error < old.Error) list[i] = hit;
                    return;
                }
                if (old.Error > list[worst].Error) worst = i;
            }
            if (list.Count < 12) list.Add(hit);
            else if (hit.Error < list[worst].Error) list[worst] = hit;
        }

        // All comparisons lie inside these margins, even when the frame
        // cuts off a few pixels of the border.
        private static bool Fits(int x, int y, Pattern p, int w, int h)
        {
            int margin = p.W / 20;
            return x >= -margin && y >= -margin && x + p.W <= w + margin && y + p.H <= h + margin;
        }

        private unsafe List<Candidate> Candidates(int* data, int pitch, int w, int h)
        {
            var list = new List<Candidate>();
            for (int y = 5; y < h - 13; ++y)
            {
                int* row = data + y * pitch;
                for (int x = 5; x < w - 13; ++x)
                {
                    int c = row[x], g = c >> 8 & 255;
                    if (Warm(c) < 48 || g < 80 || g - (c & 255) < 21) continue;
                    int rg = (c >> 16 & 255) - g;
                    if (rg < -22 || rg > 86) continue;
                    if (!Amber(row[x-1]) && !Amber(row[x+1])) continue;
                    if (!Amber(row[x-pitch]) && !Amber(row[x+pitch])) continue;
                    if (Warm(row[x-4]) > -24 && (x < 8 || Warm(row[x-8]) > -24) && (x < 16 || Warm(row[x-16]) > -24)) continue;
                    if (Warm(row[x+9]) > -22 && (x+16 >= w || Warm(row[x+16]) > -22) && (x+32 >= w || Warm(row[x+32]) > -22)) continue;
                    if (Warm(row[x-5*pitch]) > -10 && (y < 10 || Warm(row[x-10*pitch]) > -10) && (y < 20 || Warm(row[x-20*pitch]) > -10)) continue;
                    foreach (Pattern p in rough)
                    {
                        int left = x - p.Ax, top = y - p.Ay;
                        if (!Fits(left, top, p, w, h)) continue;
                        int* start = data + top * pitch + left;
                        if (Warm(start[(44*p.H/82) * pitch + 30*p.W/82]) < 12 ||
                            Warm(start[(41*p.H/82) * pitch + 10*p.W/82]) > -29 ||
                            Warm(start[(20*p.H/82) * pitch + 50*p.W/82]) > -14) continue;
                        double error = Error(start, pitch, p, false);
                        if (error < 33 * 33)
                            Keep(list, new Candidate { X = x, Y = y, Width = p.W, Error = error });
                    }
                }
            }
            return list;
        }

        public unsafe bool Find(Bitmap frame, out Rectangle icon)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            Ambiguous = false;
            icon = Rectangle.Empty;
            int w = frame.Width, h = frame.Height;
            if (w < Min - 2 || h < Min - 3) return false;
            Rectangle bounds = new Rectangle(0, 0, w, h);
            PixelFormat format = frame.PixelFormat == PixelFormat.Format32bppRgb
                ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
            BitmapData data = frame.LockBits(bounds, ImageLockMode.ReadOnly, format);
            try
            {
                int* ptr = (int*)data.Scan0;
                int pitch = data.Stride / 4;
                double best = Limit;
                foreach (Candidate c in Candidates(ptr, pitch, w, h))
                {
                    for (int width = Math.Max(Min, c.Width-5); width <= Math.Min(Max, c.Width+5); ++width)
                    for (int j = 0; j < 3; ++j)
                    {
                        Pattern p = detail[width, j];
                        int x0 = c.X - p.Ax, y0 = c.Y - p.Ay;
                        for (int y = y0-2; y <= y0+2; ++y)
                        for (int x = x0-2; x <= x0+2; ++x)
                        {
                            if (!Fits(x, y, p, w, h)) continue;
                            int* start = ptr + y * pitch + x;
                            double error = Error(start, pitch, p, false);
                            if (error < 26 * 26) error = Math.Min(error, Error(start, pitch, p, true));
                            if (error >= Limit) continue;
                            if (!icon.IsEmpty && (Math.Abs(x-icon.X) > 16 || Math.Abs(y-icon.Y) > 16))
                            {
                                Ambiguous = true;
                                icon = Rectangle.Empty;
                                return false;
                            }
                            if (error >= best) continue;
                            MatchError = best = error;
                            icon = new Rectangle(x, y, p.W, p.H);
                        }
                    }
                }
                icon.Intersect(bounds);
                return !icon.IsEmpty;
            }
            finally { frame.UnlockBits(data); }
        }
    }
}
