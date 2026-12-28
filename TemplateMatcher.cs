using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;

namespace PointKey
{
    // Native-size RGB matching. Every visible pixel must satisfy the tolerance
    // on all three channels; 95 allows +/-12 per channel, 100 is exact.
    internal sealed class TemplateMatcher : IMatcher
    {
        private struct Probe
        {
            public int X, Y, RGB;
            public Probe(int x, int y, int color) { X = x; Y = y; RGB = color; }
        }

        private readonly int width, height;
        private readonly int[] pixels;
        private readonly Probe[] probes;
        private readonly bool flat;

        public unsafe TemplateMatcher(Bitmap template)
        {
            if (template == null) throw new ArgumentNullException("template");
            width = template.Width;
            height = template.Height;
            if ((long)width * height > 16777216)
                throw new ArgumentException("이미지가 너무 큽니다. 찾을 부분만 작게 잘라 주세요.");

            pixels = new int[width * height];
            bool hasAlpha = Image.IsAlphaPixelFormat(template.PixelFormat)
                || (template.PixelFormat & PixelFormat.Indexed) != 0;
            int count = 0;
            long sumR = 0, sumG = 0, sumB = 0;
            // The six channel extrema quickly reject similar, low-contrast backgrounds.
            probes = new Probe[6];
            BitmapData data = template.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; ++y)
                {
                    int* row = (int*)((byte*)data.Scan0 + (long)y * data.Stride);
                    for (int x = 0; x < width; ++x)
                    {
                        int color = row[x];
                        // Alpha < 128 is a don't-care. Screen captures may have zero
                        // in the unused high byte of a Format32bppRgb bitmap.
                        if (hasAlpha && (color & int.MinValue) == 0)
                        {
                            pixels[y * width + x] = -1;
                            continue;
                        }
                        color &= 0xffffff;
                        pixels[y * width + x] = color;
                        Probe p = new Probe(x, y, color);
                        if (count == 0 || color < probes[0].RGB) probes[0] = p;
                        if (count == 0 || color > probes[1].RGB) probes[1] = p;
                        if (count == 0 || (color & 0xff00) < (probes[2].RGB & 0xff00)) probes[2] = p;
                        if (count == 0 || (color & 0xff00) > (probes[3].RGB & 0xff00)) probes[3] = p;
                        if (count == 0 || (color & 255) < (probes[4].RGB & 255)) probes[4] = p;
                        if (count == 0 || (color & 255) > (probes[5].RGB & 255)) probes[5] = p;
                        sumR += color >> 16;
                        sumG += color >> 8 & 255;
                        sumB += color & 255;
                        ++count;
                    }
                }
            }
            finally { template.UnlockBits(data); }
            if (count < 4) throw new ArgumentException("불투명한 픽셀이 4개 이상인 이미지를 선택해 주세요.");
            flat = count == pixels.Length && probes[0].RGB == probes[1].RGB;
            // Prefer an accent color over the template's common background.
            Func<Probe, long> contrast = p => Math.Abs((long)(p.RGB >> 16) * count - sumR)
                + Math.Abs((long)(p.RGB >> 8 & 255) * count - sumG)
                + Math.Abs((long)(p.RGB & 255) * count - sumB);
            Array.Sort(probes, (a, b) => contrast(b).CompareTo(contrast(a)));
        }

        public unsafe bool TryFind(Bitmap frame, int thresholdPercent, out Rectangle match)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            if (thresholdPercent < 80 || thresholdPercent > 100)
                throw new ArgumentOutOfRangeException("thresholdPercent", "일치율은 80~100% 사이로 설정해 주세요.");
            match = Rectangle.Empty;
            int fw = frame.Width, fh = frame.Height;
            if (width > fw || height > fh) return false;
            int tolerance = 255 * (100 - thresholdPercent) / 100;
            PixelFormat format = frame.PixelFormat == PixelFormat.Format32bppRgb
                ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
            BitmapData data = frame.LockBits(new Rectangle(0, 0, fw, fh), ImageLockMode.ReadOnly, format);
            try
            {
                if (flat) return FindFlat(data, tolerance, out match);
                Probe anchor = probes[0], lastMiss = probes[1];
                int stride = data.Stride;
                Point[] misses = null;
                for (int y = 0; y <= fh - height; ++y)
                {
                    byte* row = (byte*)data.Scan0 + (long)y * stride;
                    int* scan = (int*)(row + (long)anchor.Y * stride) + anchor.X;
                    Point left = new Point(-1, -1);
                    for (int x = 0; x <= fw - width; ++x)
                    {
                        if (!Near(scan[x], anchor.RGB, tolerance)) continue;
                        byte* candidate = row + x * 4;
                        if (!Check(candidate, stride, lastMiss, tolerance)) continue;
                        // On a near-solid background a single foreign pixel may
                        // disqualify thousands of overlapping windows. Recheck
                        // that screen location from the left and above first.
                        if (misses != null)
                        {
                            if (Rejects(candidate, stride, x, y, left, tolerance))
                            {
                                misses[x] = left;
                                continue;
                            }
                            if (Rejects(candidate, stride, x, y, misses[x], tolerance))
                            {
                                left = misses[x];
                                continue;
                            }
                        }
                        if (!Verify(candidate, stride, tolerance, ref lastMiss))
                        {
                            if (misses == null) misses = new Point[fw - width + 1];
                            misses[x] = left = new Point(x + lastMiss.X, y + lastMiss.Y);
                            continue;
                        }
                        match = new Rectangle(x, y, width, height);
                        return true;
                    }
                }
                return false;
            }
            finally { frame.UnlockBits(data); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Near(int a, int b, int t)
        {
            if (t == 0) return ((a ^ b) & 0xffffff) == 0;
            return (uint)((a & 255) - (b & 255) + t) <= (uint)(2 * t)
                && (uint)((a >> 8 & 255) - (b >> 8 & 255) + t) <= (uint)(2 * t)
                && (uint)((a >> 16 & 255) - (b >> 16 & 255) + t) <= (uint)(2 * t);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe bool Check(byte* start, int stride, Probe p, int t)
        {
            return Near(((int*)(start + (long)p.Y * stride))[p.X], p.RGB, t);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private unsafe bool Rejects(byte* start, int stride, int x, int y, Point screen, int t)
        {
            int dx = screen.X - x, dy = screen.Y - y;
            if ((uint)dx >= (uint)width || (uint)dy >= (uint)height) return false;
            int c = pixels[dy * width + dx];
            return c >= 0 && !Near(((int*)(start + (long)dy * stride))[dx], c, t);
        }

        // Test the most recent mismatch first at the next candidate. Even a
        // single differing detail then rules out repeated backgrounds cheaply.
        private unsafe bool Verify(byte* start, int stride, int t, ref Probe lastMiss)
        {
            for (int i = 1; i < probes.Length; ++i)
            {
                if (Check(start, stride, probes[i], t)) continue;
                lastMiss = probes[i];
                return false;
            }
            for (int y = 0; y < height; ++y)
            {
                int* row = (int*)(start + (long)y * stride);
                for (int x = 0; x < width; ++x)
                {
                    int c = pixels[y * width + x];
                    if (c < 0 || Near(row[x], c, t)) continue;
                    lastMiss = new Probe(x, y, c);
                    return false;
                }
            }
            return true;
        }

        // A single-color rectangle is a worst case for repeated full template
        // comparisons. Count consecutive matching rows per column in one pass.
        private unsafe bool FindFlat(BitmapData data, int t, out Rectangle match)
        {
            int[] heights = new int[data.Width];
            int color = pixels[0];
            for (int y = 0; y < data.Height; ++y)
            {
                int* row = (int*)((byte*)data.Scan0 + (long)y * data.Stride);
                int run = 0;
                for (int x = 0; x < heights.Length; ++x)
                {
                    heights[x] = Near(row[x], color, t) ? heights[x] + 1 : 0;
                    run = heights[x] >= height ? run + 1 : 0;
                    if (run != width) continue;
                    match = new Rectangle(x - width + 1, y - height + 1, width, height);
                    return true;
                }
            }
            match = Rectangle.Empty;
            return false;
        }
    }
}

