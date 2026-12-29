using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace PointKey
{
    internal sealed unsafe class PotionFinder
    {
        internal int LastBarWidth { get; private set; }

        private sealed class View : IDisposable
        {
            private readonly Bitmap image;
            private readonly BitmapData bits;
            internal readonly int Width, Height, Pitch;
            internal readonly int* Data;
            internal View(Bitmap frame)
            {
                image = frame;
                Width = frame.Width;
                Height = frame.Height;
                PixelFormat f = frame.PixelFormat == PixelFormat.Format32bppRgb
                    ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
                bits = frame.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, f);
                Pitch = bits.Stride / 4;
                Data = (int*)bits.Scan0;
            }
            public void Dispose() { image.UnlockBits(bits); }
        }

        private enum Feature { Leaf, Plus, Cyan, Potion, Green, Handle, Label }
        private static int Value(int c, Feature f)
        {
            int r = c >> 16 & 255, g = c >> 8 & 255, b = c & 255;
            switch (f)
            {
                case Feature.Leaf: return g - b;
                case Feature.Plus: return r - 44;
                case Feature.Cyan: return b - r;
                case Feature.Potion: return 2 * g - b - r;
                case Feature.Green: return g - r;
                case Feature.Handle: return g - 29;
                default: return g - 43;
            }
        }

        private struct Probe { internal int X, Y, V; }

        // Shape similarity using only the stable channels of each element.
        // Project pixel centers back to the supplied native-resolution examples.
        private sealed class Patch
        {
            private readonly Feature feature;
            private readonly Probe[] probes;
            private readonly double energy;
            private readonly int x1, y1, x2, y2;

            internal Patch(Bitmap image, Feature f, int x, int y, int left, int top, int right, int bottom, int step)
            {
                feature = f;
                x1 = left - x; y1 = top - y; x2 = right - x; y2 = bottom - y;
                var list = new List<Probe>();
                for (int j = top; j <= bottom; j += step)
                for (int i = left; i <= right; i += step)
                {
                    if (f == Feature.Potion && i >= 43 && j < 44) continue; // inventory count
                    int v = Value(image.GetPixel(i, j).ToArgb(), f);
                    energy += v * v;
                    list.Add(new Probe { X = i - x, Y = j - y, V = v });
                }
                probes = list.ToArray();
            }

            internal double Score(View view, double x, double y, double sx, double sy)
            {
                if (x + x1 * sx < 0 || x + x2 * sx >= view.Width - 1 ||
                    y + y1 * sy < 0 || y + y2 * sy >= view.Height - 1) return 0;
                double ab = 0, total = energy;
                foreach (Probe p in probes)
                {
                    double px = x + p.X * sx, py = y + p.Y * sy;
                    int i = (int)px, j = (int)py;
                    int* pixel = view.Data + j * view.Pitch + i;
                    double u = px-i, v = py-j;
                    double a = Value(pixel[0], feature) * (1-u) + Value(pixel[1], feature) * u;
                    double b = Value(pixel[view.Pitch], feature) * (1-u) + Value(pixel[view.Pitch+1], feature) * u;
                    double value = a * (1-v) + b * v;
                    ab += p.V * value;
                    total += value * value;
                }
                return 2 * ab / total;
            }
        }

        private readonly Patch leaf, plus, potion, green, title, roughTitle, idle, active, label;
        private readonly Patch[] syllables;
        public PotionFinder()
        {
            using (Bitmap b = Load(1))
            {
                leaf = new Patch(b, Feature.Leaf, 14, 9, 5, 1, 23, 17, 1);
                plus = new Patch(b, Feature.Plus, 173, 9, 166, 3, 180, 15, 1);
            }
            using (Bitmap b = Load(2))
            {
                potion = new Patch(b, Feature.Potion, 0, 0, 20, 26, 74, 80, 2);
                green = new Patch(b, Feature.Green, 0, 0, 25, 45, 68, 77, 2);
                roughTitle = new Patch(b, Feature.Cyan, 0, 0, 94, 25, 302, 42, 3);
                title = new Patch(b, Feature.Cyan, 0, 0, 94, 24, 302, 43, 1);
                // Check each syllable separately, so a single different grade
                // or a different ending cannot hide in the average score.
                int[] starts = { 94, 111, 134, 152, 169, 192, 210, 233, 250, 267, 285 };
                syllables = new Patch[starts.Length];
                for (int i = 0; i < starts.Length; ++i)
                    syllables[i] = new Patch(b, Feature.Cyan, 0, 0, starts[i], 24, starts[i]+16, 43, 1);
                idle = new Patch(b, Feature.Handle, 135, 70, 126, 55, 144, 84, 1);
            }
            using (Bitmap b = Load(3))
                active = new Patch(b, Feature.Handle, 154, 17, 145, 2, 163, 31, 1);
            using (Bitmap b = Load(4))
                label = new Patch(b, Feature.Label, 47, 19, 26, 9, 67, 30, 1);
        }

        private static Bitmap Load(int index)
        {
            using (Stream s = typeof(PotionFinder).Assembly.GetManifestResourceStream("Recovery" + index + ".png"))
            using (var b = new Bitmap(s)) return new Bitmap(b);
        }

        private static bool Gold(int c)
        {
            int r = c >> 16 & 255, g = c >> 8 & 255, b = c & 255;
            return r >= 100 && r - b >= 21 && g - b >= 14 && r - g >= -6 && r - g < 37;
        }

        // The counter, the maximum and the fill between the two symbols vary.
        public bool FindBar(Bitmap frame, out Point open)
        {
            LastBarWidth = 0;
            open = Point.Empty;
            int width = 0;
            double best = 0;
            using (var v = new View(frame))
            for (int y = 4; y < v.Height - 4; ++y)
            {
                int* line = v.Data + y * v.Pitch;
                for (int i = 70; i < v.Width - 4; ++i)
                {
                    if (!Gold(line[i])) continue;
                    int left = i;
                    while (i < v.Width && Gold(line[i])) ++i;
                    int length = i - left;
                    if (length < 3 || length > 23) continue;
                    int cx = (left + i - 1) / 2;
                    if (!Gold(line[cx-v.Pitch]) && !Gold(line[cx+1-v.Pitch])) continue;
                    if (!Gold(line[cx+v.Pitch]) && !Gold(line[cx+1+v.Pitch])) continue;
                    // At half scale the two anchors are about 80 pixels apart.
                    // Keep the combined template threshold unchanged for the smaller glyphs.
                    for (int d = Math.Max(74, length * 12); d <= Math.Min(cx-5, Math.Min(322, length * 30)); ++d)
                    {
                        int p = line[cx-d], g = p >> 8 & 255;
                        if (g < 65 || g - (p & 255) < 48 || g - (p >> 16 & 255) < 21) continue;
                        double scale = d / 159.0;
                        double a = leaf.Score(v, cx-d, y, scale, scale);
                        if (a < (d < 100 ? 0.77 : 0.80)) continue;
                        double b = plus.Score(v, cx, y, scale, scale);
                        int center = cx;
                        if (length % 2 == 0)
                        {
                            double alternate = plus.Score(v, cx+1, y, scale, scale);
                            if (alternate > b) { center = cx+1; b = alternate; }
                        }
                        if (b < 0.76 || a+b < 1.63) continue;
                        if (best > 0 && (Math.Abs(cx-open.X) > 5 || Math.Abs(y-open.Y) > 5))
                        {
                            open = Point.Empty;
                            return false;
                        }
                        if (a + b <= best) continue;
                        best = a + b;
                        width = (int)Math.Round(191 * (d + center - cx) / 159.0);
                        open = new Point(center, y);
                    }
                }
            }
            if (best <= 0) return false;
            LastBarWidth = width;
            return true;
        }

        private static bool Cyan(int c)
        {
            int r = c >> 16 & 255, g = c >> 8 & 255, b = c & 255;
            return b > 108 && b-r > 72 && g-r > 47 && b > g;
        }

        private static double At(Patch p, View view, Rectangle row)
        {
            double sx = row.Width / 499.0, sy = row.Height / 100.0;
            return p.Score(view, row.X + (sx-1)*0.5, row.Y + (sy-1)*0.5, sx, sy);
        }

        private bool Valid(View v, Rectangle row)
        {
            if (!(row.Width >= 312 && row.Width <= 1010 && row.X >= 0 && row.Y >= 0 &&
                Math.Abs(row.Height - row.Width * 100.0 / 499) <= 2 &&
                row.X <= v.Width - row.Width && row.Y <= v.Height - row.Height)) return false;
            for (int i = 0; i < syllables.Length; ++i)
                if (At(syllables[i], v, row) < (i == 0 ? 0.84 : 0.76)) return false;
            return At(title, v, row) >= 0.83 && At(potion, v, row) >= 0.82 && At(green, v, row) >= 0.74;
        }

        private Rectangle FitRow(View v, int left, int top, int span)
        {
            int estimated = (int)Math.Round(499.0 * span / 208);
            double best = 0.78;
            Rectangle hit = Rectangle.Empty;
            for (int w = estimated-6; w <= estimated+6; ++w)
            {
                int h0 = (int)Math.Round(w * 100.0 / 499);
                int x0 = left - (int)Math.Round(w * 94.0 / 499);
                for (int h = h0-1; h <= h0+1; ++h)
                {
                    int y0 = top - (int)Math.Round(h * 0.25);
                    for (int y = y0-1; y <= y0+1; ++y)
                    for (int x = x0-1; x <= x0+1; ++x)
                    {
                        if (x < 0 || y < 0 || x+w > v.Width || y+h > v.Height) continue;
                        Rectangle r = new Rectangle(x, y, w, h);
                        double rough = At(roughTitle, v, r);
                        if (rough < 0.74 || rough < best-0.06) continue;
                        double score = At(title, v, r);
                        if (score <= best) continue;
                        best = score;
                        hit = r;
                    }
                }
            }
            return Valid(v, hit) ? hit : Rectangle.Empty;
        }

        public bool FindRow(Bitmap frame, out Rectangle row)
        {
            row = Rectangle.Empty;
            using (var v = new View(frame))
            for (int y = 13; y < v.Height - 40; ++y)
            {
                int* line = v.Data + y * v.Pitch;
                for (int i = 55; i < v.Width - 135; ++i)
                {
                    if (!Cyan(line[i])) continue;
                    int start = i;
                    while (i < v.Width && Cyan(line[i])) ++i;
                    if (i-start < 5 || i-start > 34 || Cyan(line[(start+i)/2-v.Pitch])) continue;
                    int left = v.Width, right = -1, top = v.Height, bottom = -1;
                    for (int x = start-18; x < Math.Min(v.Width, start+450); ++x)
                    {
                        if (right >= 0 && x-right > 24) break;
                        for (int j = y-2; j < y+40; ++j)
                        {
                            if (!Cyan(v.Data[j*v.Pitch+x])) continue;
                            left = Math.Min(left, x); right = x;
                            top = Math.Min(top, j); bottom = Math.Max(bottom, j);
                        }
                    }
                    int span = right-left+1;
                    if (span < 128 || span > 425 || Math.Abs(bottom-top+1 - span*18.0/208) > 3) continue;
                    Rectangle candidate = FitRow(v, left, top, span);
                    if (candidate.IsEmpty) continue;
                    if (!row.IsEmpty && (Math.Abs(row.X-candidate.X)>6 || Math.Abs(row.Y-candidate.Y)>6))
                    {
                        row = Rectangle.Empty;
                        return false;
                    }
                    row = candidate;
                    i = right;
                }
            }
            return !row.IsEmpty;
        }

        private static int X(Rectangle r, int x) { return r.Left + (int)((x + 0.5) * r.Width / 499); }
        private static int Y(Rectangle r, int y) { return r.Top + (int)((y + 0.5) * r.Height / 100); }

        private bool Slider(View v, Rectangle row, out Point knob, out Point rightEnd)
        {
            knob = rightEnd = Point.Empty;
            if (!Valid(v, row)) return false;
            double sx = row.Width / 499.0, sy = row.Height / 100.0;
            int cy = Y(row, 70);
            double best = 0.73;
            for (int x = X(row, 131); x <= X(row, 258); ++x)
            for (int y = cy-2; y <= cy+2; ++y)
            {
                if (Value(v.Data[(y-(int)Math.Round(13*sy))*v.Pitch+x], Feature.Handle) < 14) continue;
                double value = Math.Max(idle.Score(v,x,y,sx,sy), active.Score(v,x,y,sx,sy));
                if (value <= best) continue;
                best = value;
                knob = new Point(x, y);
            }
            if (knob.IsEmpty) return false;
            rightEnd = new Point(X(row, 255), cy);
            return true;
        }

        public bool FindSlider(Bitmap frame, Rectangle row, out Point knob, out Point rightEnd)
        {
            using (var v = new View(frame)) return Slider(v, row, out knob, out rightEnd);
        }

        public bool IsMaximum(Bitmap frame, Rectangle row)
        {
            using (var v = new View(frame))
            {
                Point knob, end;
                if (!Slider(v, row, out knob, out end) || knob.X < X(row, 247)) return false;
                // The track between the knob and the plus button must be gone.
                int total = 0, n = 0;
                for (int x = 10; x <= 14; ++x)
                for (int y = 61; y <= 78; y += 4)
                {
                    int c = v.Data[Y(row, y)*v.Pitch + knob.X + (int)Math.Round(x*row.Width/499.0)];
                    total += c >> 8 & 255; ++n;
                }
                if (total < 26*n) return false;
                // Check the gap to the plus glyph as well. This distinguishes
                // the last pixel of travel from a merely near-full slider.
                int widest = 0;
                double center = 0;
                for (int y = Y(row,67); y <= Y(row,73); ++y)
                {
                    int* line = v.Data + y * v.Pitch;
                    for (int x = X(row,264); x <= X(row,291); ++x)
                    {
                        if ((line[x] >> 8 & 255) < 56) continue;
                        int first = x;
                        while (x <= X(row,291) && (line[x] >> 8 & 255) >= 56) ++x;
                        if (x-first <= widest) continue;
                        widest = x-first;
                        center = (first+x-1) * 0.5;
                    }
                }
                double sx = row.Width / 499.0;
                return widest >= 10*sx && widest <= 21*sx &&
                    Math.Abs(center-knob.X-24.5*sx) < 0.93;
            }
        }

        public bool FindUse(Bitmap frame, Rectangle row, out Point use)
        {
            use = Point.Empty;
            using (var v = new View(frame))
            {
                if (!Valid(v, row)) return false;
                double best = 0.78;
                int cx = X(row,449), cy = Y(row,70);
                for (int x = cx-5; x <= cx+5; ++x)
                for (int y = cy-4; y <= cy+4; ++y)
                {
                    double value = label.Score(v, x, y, row.Width/499.0, row.Height/100.0);
                    if (value <= best) continue;
                    best = value;
                    use = new Point(x, y);
                }
                return !use.IsEmpty;
            }
        }
    }
}


