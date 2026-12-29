using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;

namespace PointKey
{
    // The built-in 10 x 44 gold mark has a pale stem, an orange neck and a
    // shaded dot. Search the frame once for stems, then fit scales locally.
    internal sealed class Exclamation : IMatcher
    {
        private readonly TemplateMatcher exact;
        private readonly int[] reference = new int[440];

        public Exclamation(Bitmap template)
        {
            if (template == null) throw new ArgumentNullException("template");
            if (template.Width != 10 || template.Height != 44)
                throw new ArgumentException("기본 느낌표 이미지의 크기가 올바르지 않습니다.");
            exact = new TemplateMatcher(template);
            for (int y = 0; y < 44; ++y)
                for (int x = 0; x < 10; ++x)
                    reference[y * 10 + x] = template.GetPixel(x, y).ToArgb();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Pale(int c)
        {
            int r = (c >> 16) & 255;
            if (r < 125) return false;
            int g = (c >> 8) & 255, b = c & 255;
            return g >= 118 && r - g >= -36 && r - g <= 53 && b >= 43 && r - b >= 14 && g - b >= 30 && g - b <= 132;
        }

        // The same orange dot can look almost neutral over turquoise water.
        // Compare red-green contrast to its own shaft to cancel a shared tint.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Orange(int c, int stem)
        {
            int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
            int tint = ((stem >> 16) & 255) - ((stem >> 8) & 255);
            return r >= 115 && g >= 62 && r-g >= tint+13 && g-b >= 17;
        }

        // Every scanline through the center of the supplied mark contains
        // gold. A good average color can otherwise conceal an interrupted
        // stroke, a white flash or a missing section of the symbol.
        private static bool Gold(int c)
        {
            int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
            return r >= 117 && g >= 64 && b >= 20 && r-g >= -39 &&
                r-b >= 10 && g-b >= 16 && g-b <= 139;
        }

        private static unsafe bool Shaded(int* start, int stride, int w, int h, int y, int stem)
        {
            for (int i = At(y-1,h); i <= At(y+1,h); ++i)
            {
                int* row = start + i * stride;
                int center = row[w/2];
                if (!Orange(center,stem)) continue;
                for (int j = 1; j <= 2; ++j)
                {
                    int offset = (2*j+1)*w/20;
                    int a = row[offset], b = row[w-1-offset];
                    int green = ((center >> 8) & 255) + 8;
                    if ((Gold(a) && ((a >> 8) & 255) >= green) ||
                        (Gold(b) && ((b >> 8) & 255) >= green)) return true;
                }
            }
            return false;
        }

        // The head and dot are both wider than the neck. The interior
        // comparison alone cannot tell a six-pixel strip from a full mark.
        private static unsafe bool Wide(int* start, int stride, int w, int h, int y0, int y1)
        {
            int left = 0, right = 0, edge = w <= 10 ? 1 : 2;
            int broad = 0;
            for (int y = y0; y <= y1; ++y)
            {
                int* row = start + At(y,h)*stride;
                bool a = Gold(row[edge]), b = Gold(row[w-1-edge]);
                if (a) ++left;
                if (b) ++right;
                // Blending can replace one edge column with the water color.
                // Measure the remaining shoulder, never the outside background.
                if (w >= 8 && (a || b) && Gold(row[edge+1]) && Gold(row[w-2-edge])) ++broad;
            }
            int needed = (y1-y0+1)/2;
            return (left >= needed && right >= needed) || broad >= needed+1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Similar(int color, int anchor)
        {
            return (uint)((color & 255) - (anchor & 255) + 15) <= 30 &&
                (uint)(((color >> 8) & 255) - ((anchor >> 8) & 255) + 15) <= 30 &&
                (uint)(((color >> 16) & 255) - ((anchor >> 16) & 255) + 15) <= 30;
        }

        // At five pixels wide, bicubic resampling can give the tapered
        // shaft a gradual brightness ramp. It must still be unbroken.
        private static unsafe bool SmoothShaft(int* shaft, int stride)
        {
            for (int k = 2; k <= 10; ++k)
            {
                int c = shaft[-k * stride];
                if (!Pale(c) || !Similar(c, shaft[-(k+1) * stride])) return false;
            }
            return true;
        }

        public bool TryFind(Bitmap frame, int thresholdPercent, out Rectangle match)
        {
            return TryFind(frame, thresholdPercent, 0, out match);
        }

        // Use the actual client height even when the second check captures
        // only the small patch around a candidate. Unknown sizes keep the
        // original minimum to avoid accepting tiny glints on large displays.
        internal unsafe bool TryFind(Bitmap frame, int thresholdPercent, int clientHeight, out Rectangle match)
        {
            if (thresholdPercent >= 100) return exact.TryFind(frame, thresholdPercent, out match);
            if (thresholdPercent < 80) throw new ArgumentOutOfRangeException("thresholdPercent");
            if (frame == null) throw new ArgumentNullException("frame");
            match = Rectangle.Empty;
            int w = frame.Width, h = frame.Height;
            bool compact = clientHeight > 0 && clientHeight <= 1080;
            int minHeight = compact ? 22 : 26;
            if (w < 5 || h < minHeight) return false;
            var format = frame.PixelFormat == PixelFormat.Format32bppRgb ?
                PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
            BitmapData bits = frame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, format);
            try
            {
                int* origin = (int*)bits.Scan0;
                int stride = bits.Stride / 4;
                int best = int.MaxValue;
                // Even the smallest scale contains a continuous bright core.
                for (int y = 10; y < h - 8; y += 3)
                {
                    if (best < int.MaxValue && y >= match.Bottom - match.Height / 4) return true;
                    int* row = origin + (long)y * stride;
                    for (int x = 2; x < w - 2; x += 2)
                    {
                        if (!Pale(row[x]) || !Pale(row[x - stride * 4]) || !Pale(row[x + stride * 4])) continue;
                        int l = x, r = x;
                        int anchor = row[x];
                        while (l > 0 && l > x - 14 && Similar(row[l - 1], anchor)) --l;
                        while (r + 1 < w && Similar(row[r + 1], anchor)) ++r;
                        x = r;
                        if (r - l < 1 || r - l > 13) continue;
                        int center = (l + r + 1) / 2;
                        int end = y + 4;
                        int stop = Math.Min(h - (compact ? 4 : 6), y + 42);
                        int green = (row[center] >> 8) & 255;
                        while (end < stop)
                        {
                            int c = origin[(long)end * stride + center];
                            if (!Pale(c) || ((c >> 8) & 255) + 20 < green) break;
                            ++end;
                        }
                        if (end >= stop || end < (compact ? 15 : 18)) continue;
                        // Test for a drop in green AND a warmer hue at the
                        // neck before fitting scales. Bright water ripples
                        // can vary in brightness without this hue change.
                        int shaft = origin[(long)(end-4) * stride + center];
                        if (!Pale(shaft)) continue;
                        // The lower shaft has a continuous pale core even at
                        // the smallest scale. Skip isolated glitter cheaply.
                        int stable = 0;
                        for (int k = 2; k <= 10; ++k)
                            if (Similar(origin[(long)(end-k) * stride + center],shaft)) ++stable;
                        if (stable < 7 && (!compact || stable < 5 ||
                            !SmoothShaft(origin + (long)end * stride + center, stride))) continue;
                        int upper = ((shaft >> 8) & 255) - 18;
                        bool orange = false;
                        for (int k = 0; k <= 5 && end + k < h; ++k)
                        {
                            int neck = origin[(long)(end+k) * stride + center];
                            if (((neck >> 8) & 255) <= upper && Orange(neck,shaft)) { orange = true; break; }
                        }
                        if (!orange) continue;
                        Fit(origin, stride, w, h, center, end, thresholdPercent,
                            minHeight, stable < 7 ? 24 : 66, ref match, ref best);
                        if (best == 0) return true;
                    }
                }
                return best < int.MaxValue;
            }
            finally { frame.UnlockBits(bits); }
        }

        // Map a pixel center from the original mark to the nearest sample.
        private static int At(int y, int h) { return (2 * y + 1) * h / 88; }

        private unsafe void Fit(int* origin, int stride, int fw, int fh, int center, int end,
                                int threshold, int minHeight, int maxHeight, ref Rectangle match, ref int best)
        {
            for (int h = minHeight; h <= maxHeight; ++h)
            {
                int w = (h * 10 + 22) / 44;
                int left = center - w / 2;
                int top = end - At(33, h);
                for (int y = top - 3; y <= top + 1; ++y)
                {
                    if (y < 0 || y + h > fh) continue;
                    for (int x = left - 1; x <= left + 1; ++x)
                    {
                        if (x < 0 || x + w > fw) continue;
                        int score = Score(origin + (long)y * stride + x, stride, w, h, threshold);
                        if (score >= best) continue;
                        best = score;
                        match = new Rectangle(x, y, w, h);
                        if (score == 0) return;
                    }
                }
            }
        }

        private unsafe int Score(int* start, int stride, int w, int h, int threshold)
        {
            int* line = start + w / 2;
            int stem = line[At(24, h) * stride];
            if (!Pale(stem)) return int.MaxValue;
            // The top inset and dot each darken to orange, separated by a pale
            // shaft. A solid yellow stripe or a flat exclamation cannot pass.
            int stemG = (stem >> 8) & 255;
            int inset = line[At(4, h) * stride], dot = line[At(38, h) * stride];
            int insetG = (inset >> 8) & 255, dotG = (dot >> 8) & 255;
            int baseG = Math.Max((line[At(42, h) * stride] >> 8) & 255, (line[At(41, h) * stride] >> 8) & 255);
            if (stemG - insetG < 29 || stemG - dotG < 15 || baseG - dotG < 10 ||
                !Orange(inset,stem) || !Orange(dot,stem)) return int.MaxValue;
            // Require a visible taper on at least one side of the stem.
            int* neck = start + At(31, h) * stride;
            if (Similar(neck[w / 6], stem) && Similar(neck[w - 1 - w / 6], stem)) return int.MaxValue;
            for (int y = At(2,h); y <= At(41,h); ++y)
            {
                int* row = start + y * stride;
                if (!Gold(row[9*w/20]) || !Gold(row[11*w/20])) return int.MaxValue;
                if (y >= At(12,h) && y <= At(29,h))
                {
                    // In a five-pixel glyph the taper can leave just the
                    // center and one adjacent pixel fully inside the shaft.
                    if (w == 5 && y > At(20,h))
                    {
                        if (!Gold(row[1]) && !Gold(row[3])) return int.MaxValue;
                        continue;
                    }
                    int side = y <= At(20,h) ? w/4 : 7*w/20;
                    for (int x = side; x < w-side; ++x)
                        if (!Gold(row[x])) return int.MaxValue;
                }
            }
            if (!Shaded(start,stride,w,h,4,stem) || !Shaded(start,stride,w,h,38,stem)) return int.MaxValue;
            int capG = (line[At(1,h) * stride] >> 8) & 255;
            if (capG < insetG + 9) return int.MaxValue;
            int neckG = Math.Min((line[At(33,h)*stride] >> 8) & 255,
                                 (line[At(34,h)*stride] >> 8) & 255);
            int rimG = Math.Max((line[At(35,h)*stride] >> 8) & 255,
                                (line[At(36,h)*stride] >> 8) & 255);
            if (stemG - neckG < 24) return int.MaxValue;
            if (rimG - neckG < (h < 34 ? 2 : 5))
            {
                // At half scale the neck and rim can merge into one row.
                // Both sides must then brighten or become distinctly more
                // golden into the dot. Sunlit water can mask the brightness.
                if (w != 5) return int.MaxValue;
                int* waist = start + At(33,h) * stride;
                int* lower = start + At(38,h) * stride;
                for (int x = 1; x <= 3; x += 2)
                {
                    int a = waist[x], b = lower[x];
                    int red = ((b >> 16) & 255) - ((a >> 16) & 255);
                    int green = ((b >> 8) & 255) - ((a >> 8) & 255);
                    int blue = (b & 255) - (a & 255);
                    if (green < 25 && (red < 20 || red - blue < 40)) return int.MaxValue;
                }
            }
            if (!Wide(start,stride,w,h,6,13) || !Wide(start,stride,w,h,36,41))
                return int.MaxValue;
            // The cap fades into the stem through intermediate gold tones,
            // rather than jumping from orange to a flat stripe.
            bool gradient = false;
            for (int y = 5; y <= 9; ++y)
            {
                int g = (line[At(y,h)*stride] >> 8) & 255;
                if (g >= insetG+3 && g <= stemG-6) gradient = true;
            }
            if (!gradient) return int.MaxValue;
            // Estimate per-channel illumination from the pale stem. Compare
            // only the masked interior to avoid background-dependent edges.
            int dr = 0, dg = 0, db = 0;
            for (int y=14; y<=26; y+=3)
            {
                int observed = line[At(y,h)*stride], expected = reference[y*10+5];
                dr += ((observed >> 16) & 255) - ((expected >> 16) & 255);
                dg += ((observed >> 8) & 255) - ((expected >> 8) & 255);
                db += (observed & 255) - (expected & 255);
            }
            dr /= 5; dg /= 5; db /= 5;
            int limit = 4 + (100 - threshold) * 3 / 2;
            int error = 0, count = 0;
            for (int y = 1; y < 43; ++y)
            {
                int* row = start + At(y, h) * stride;
                int margin = y < 20 || y >= 36 ? 2 : (w == 5 ? 4 : 3);
                for (int x = margin; x < 10 - margin; ++x)
                {
                    int t = reference[y * 10 + x];
                    if (t >= 0) continue;
                    int c = row[(2 * x + 1) * w / 20];
                    error += Math.Abs(((c >> 16) & 255) - ((t >> 16) & 255) - dr)
                        + Math.Abs(((c >> 8) & 255) - ((t >> 8) & 255) - dg)
                        + Math.Abs((c & 255) - (t & 255) - db);
                    ++count;
                }
                if (error > 660 * limit) return int.MaxValue;
            }
            return error <= count * 3 * limit ? error : int.MaxValue;
        }
    }
}
