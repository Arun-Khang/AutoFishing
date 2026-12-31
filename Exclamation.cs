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
                return best < int.MaxValue || TryMuted(origin,stride,w,h,minHeight,thresholdPercent,out match);
            }
            finally { frame.UnlockBits(bits); }
        }

        // Faint gold can lose the orange hue change at the neck after
        // resampling. Only run this second pass if the original detector found
        // nothing. Use the two recessed centers as scale and position anchors.
        // Green-channel profile down the interior of the 8 x 34 sample.
        private static readonly byte[] mutedProfile = {
            185,170,132,125,134,152,160,171,176,179,181,181,180,180,181,182,182,
            183,185,187,187,189,190,192,193,188,153,163,142,127,142,172,187
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int G(int c) { return (c>>8)&255; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Warm(int c)
        {
            int r=(c>>16)&255, g=G(c), b=c&255;
            return r>=94 && g>=68 && b>=24 && r-g>=-12 && r-g<=68 &&
                r-b>=24 && g-b>=11 && g-b<=108;
        }

        private static unsafe bool Recess(int* p, int stride, bool top)
        {
            int g=G(*p);
            if (!Warm(*p) || ((*p>>16)&255)-g<10) return false;
            if (g<G(p[-stride]) && g<=G(p[stride])) return true;
            if (!top) return false;
            // The wide top recess may shift one row with noise. Compare
            // three-row averages there, keeping the dot separate from the neck.
            return G(p[stride])<G(p[-2*stride]) && G(p[-stride])<=G(p[2*stride]);
        }

        private static unsafe bool Shoulders(int* p, int offset)
        {
            int a=p[-offset], b=p[offset], g=G(*p);
            return G(a)+G(b)-2*g>=17 && Math.Min(G(a),G(b))>=g-5 && Warm(a) && Warm(b);
        }

        private static unsafe int MeanGreen(int* p, int stride)
        {
            return (G(p[-stride])+G(*p)+G(p[stride])+1)/3;
        }

        private static unsafe bool MutedShape(int* p, int stride, int d, int width, int threshold)
        {
            // p is the upper recess. The dot lies d pixels below it.
            int* dot=p+d*stride;
            int edge=(3*d+13)/26;
            int cap=G(p[-edge*stride]);
            int baseG=G(dot[edge*stride]);
            int inner=(2*d+13)/26;
            cap=Math.Max(cap,G(p[-inner*stride]));
            baseG=Math.Max(baseG,G(dot[inner*stride]));
            int shoulder=Math.Max(2,(width+1)/4);
            if (cap<G(*p)+10 || baseG<G(*dot)+10 ||
                !Shoulders(p,shoulder) || !Shoulders(dot,shoulder)) return false;

            int shaft=MeanGreen(p+((12*d+13)/26)*stride,stride);
            int lower=MeanGreen(p+((20*d+13)/26)*stride,stride);
            if (shaft<Math.Max(G(*p),G(*dot))+19 || lower<shaft+2) return false;
            int aDrop=shaft-G(*p), bDrop=shaft-G(*dot);
            if (Math.Min(aDrop,bDrop)*2<Math.Max(aDrop,bDrop)) return false;
            int* waist=dot-edge*stride;
            int side=(width+1)/3;
            if (lower-G(waist[0])<10 && lower-G(waist[-stride])<10 && lower-G(waist[stride])<10)
                return false;
            if (G(waist[-side])>=lower-12 && G(waist[side])>=lower-12) return false;
            // Reject broken shafts and gaps even if the average would match.
            for (int i=0;i<=d;++i)
            {
                int* row=p+i*stride;
                if (!Warm(row[0]) || !Warm(row[-1])) return false;
                if (i>=d/4 && i<=d*3/4 && (!Warm(row[1]) || Math.Abs(G(row[-1])-G(row[0]))>23 ||
                    Math.Abs(G(row[1])-G(row[0]))>23)) return false;
            }

            // Normalized correlation discounts a shift in water brightness
            // and contrast. No background pixel is part of the reference.
            double a=0,b=0,aa=0,bb=0,ab=0;
            int n=mutedProfile.Length;
            for (int i=0;i<n;++i)
            {
                // Stay inside the checked rows for subpixel samples at either edge.
                double y=Math.Max(-edge,Math.Min(d+edge,(i-3)*d/26.0));
                int j=(int)Math.Floor(y);
                double v=G(p[j*stride]);
                if (y>j) v+=(G(p[(j+1)*stride])-v)*(y-j);
                int t=mutedProfile[i];
                a+=v; b+=t; aa+=v*v; bb+=t*t; ab+=v*t;
            }
            double minimum=.86+(threshold-95)*.006;
            return n*ab-a*b>=minimum*Math.Sqrt((n*aa-a*a)*(n*bb-b*b));
        }

        private static unsafe bool TryMuted(int* origin,int stride,int w,int h,int minHeight,
                                            int threshold,out Rectangle hit)
        {
            hit=Rectangle.Empty;
            int minGap=(minHeight*26+16)/34;
            for (int y=2; y<h-minGap-2; ++y)
            {
                int* row=origin+(long)y*stride;
                for (int x=2;x<w-2;++x)
                {
                    int* p=row+x;
                    if (G(*p)+17>G(p[9*stride]) || G(*p)>=G(p[-2*stride]) ||
                        !Recess(p,stride,true) || !Warm(p[9*stride])) continue;
                    // Most warm water has no pair of brighter flanks.
                    // Test all possible shoulder widths before scanning down.
                    if (!Shoulders(p,2) && (x<3 || x+3>=w || !Shoulders(p,3)) &&
                        (x<4 || x+4>=w || !Shoulders(p,4))) continue;
                    for (int d=minGap;d<=50 && y+d+2<h;++d)
                    {
                        if (!Recess(p+d*stride,stride,false)) continue;
                        int height=(34*d+13)/26, width=(10*height+22)/44;
                        int top=y-(3*d+13)/26, left=x-width/2;
                        if (height<minHeight || top<0 || left<0 || left+width>w || top+height>h ||
                            y+d+(3*d+13)/26>=h) continue;
                        if (!MutedShape(p,stride,d,width,threshold)) continue;
                        hit=new Rectangle(left,top,width,height);
                        return true;
                    }
                }
            }
            return false;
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
            if (error>count*3*limit) return int.MaxValue;
            // On muted, two-color imitations both recesses have identical
            // ink and the two central columns are a perfectly uniform fill.
            if (stemG<210 && inset==dot && line[At(4,h)*stride-1]==line[At(38,h)*stride-1])
            {
                for (int i=At(11,h);i<=At(24,h);++i)
                    if (line[i*stride]!=stem || line[i*stride-1]!=stem) return error;
                return int.MaxValue;
            }
            return error;
        }
    }
}
