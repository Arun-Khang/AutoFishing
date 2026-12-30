using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.RegularExpressions;

namespace PointKey
{
    // Reads only the fraction between the two verified life-energy HUD anchors.
    // All coordinates are relative to the client capture, including LastArea.
    internal sealed class EnergyReader : IDisposable
    {
        private readonly PotionFinder finder = new PotionFinder();
        private readonly KoreanOcr ocr = new KoreanOcr();
        private readonly Bitmap small = new Bitmap(115*3, 15*3, PixelFormat.Format32bppRgb);
        private readonly Bitmap large = new Bitmap(115*4, 15*4, PixelFormat.Format32bppRgb);
        // Enlarging the height a little more than the width keeps the slash
        // separate when only 6-8 pixels of the original digits remain.
        private readonly Bitmap compact = new Bitmap(115*3, 54, PixelFormat.Format32bppRgb);
        // Zero keeps grayscale, positive values set white thresholds and
        // negative values specify the radius for sharpening.
        private static readonly int[] Filters = { 0, 95, 112, 125, -3, -4, -5, 64 };
        private byte[] sheet, narrowSheet, tallerSheet;
        private readonly Bitmap taller = new Bitmap(300, 48, PixelFormat.Format32bppRgb);
        private readonly Bitmap narrow = new Bitmap(300, 45, PixelFormat.Format32bppRgb);
        private static readonly int[] NarrowFilters = { 0, -3, -4, -5, -6, -7, -8, -9 };
        private static readonly Regex Fraction = new Regex(
            @"^(0|[1-9][0-9]{0,6}|[1-9][0-9]{0,2}(?:,[0-9]{3}){1,2})/([1-9][0-9]{3,5}|[1-9][0-9]{0,2},[0-9]{3})$",
            RegexOptions.CultureInvariant);
        internal Rectangle LastArea { get; private set; }
        internal int BarWidth { get { return finder.LastBarWidth; } }

        public void Dispose()
        {
            small.Dispose();
            large.Dispose();
            compact.Dispose();
            narrow.Dispose();
            taller.Dispose();
        }

        public int? Read(Bitmap frame)
        {
            LastArea = Rectangle.Empty;
            Point open;
            if (frame == null || !KoreanOcr.Available || !finder.FindBar(frame, out open)) return null;
            double scale = finder.LastBarWidth / 191.0;
            Rectangle area = Rectangle.FromLTRB((int)Math.Round(open.X - 137*scale),
                (int)Math.Round(open.Y - 7*scale), (int)Math.Round(open.X - 22*scale),
                (int)Math.Round(open.Y + 8*scale));
            if (!new Rectangle(Point.Empty, frame.Size).Contains(area)) return null;

            // Do not use the green fill or clamp the value to its denominator:
            // potion use can legitimately put the current value above the cap.
            int? current = scale < .8 ? ReadCompact(frame, area, scale) : ReadStandard(frame, area);
            if (current >= 1000 && current <= 9999 && FadedPrefix(frame, area)) return null;
            if (current.HasValue) LastArea = area;
            return current;
        }

        // A faded leading stroke can be lost by every OCR variant. Only
        // withhold suspicious four-digit readings. Never invent a digit.
        private static bool FadedPrefix(Bitmap frame, Rectangle area)
        {
            double scale = area.Width / 115.0;
            int left = 0, right = area.Width-1;
            while (left < area.Width/3 && !BrightColumn(frame, area, left)) ++left;
            while (right > 2*area.Width/3 && !BrightColumn(frame, area, right)) --right;
            if (left >= area.Width/3 || right <= 2*area.Width/3 ||
                left + right + 1 - area.Width < 5*scale) return false;

            // Look one digit to the left of the bright run. A vertical
            // stroke has a brighter middle and darker pixels on both sides.
            int reach = Math.Max(2, (int)Math.Round(2.4*scale));
            int y0 = area.Height/4, y1 = area.Height-y0;
            int start = Math.Max(reach, left-(int)Math.Ceiling(9*scale));
            int end = left-(int)Math.Round(3*scale);
            for (int x=start; x<=end; ++x)
            {
                int hits = 0;
                for (int y=y0; y<y1; ++y)
                {
                    int center = White(frame,area,x,y);
                    int a = White(frame,area,x-reach,y), b = White(frame,area,x+reach,y);
                    if (center < 110 && center >= Math.Max(a,b)+12) ++hits;
                }
                if (hits*4 >= 3*(y1-y0)) return true;
            }
            return false;
        }

        private static bool BrightColumn(Bitmap frame, Rectangle area, int x)
        {
            for (int y=1; y<area.Height-1; ++y)
                if (White(frame,area,x,y) >= 110) return true;
            return false;
        }

        private static int White(Bitmap frame, Rectangle area, int x, int y)
        {
            var c = frame.GetPixel(area.X+x,area.Y+y);
            return Math.Min(c.R,Math.Min(c.G,c.B));
        }

        private int? ReadStandard(Bitmap frame, Rectangle area)
        {
            int? a = ReadAt(frame, area, small, 0);
            int? b = ReadAt(frame, area, large, 128);
            if (a.HasValue && a == b) return a;
            int? c = ReadAt(frame, area, large, 0);
            return c.HasValue && (c == a || c == b) ? c : null;
        }

        // One OCR pass over separated rows avoids multiple recognizer calls
        // per sample. The thresholded rows preserve bright text on green
        // fill, sharpened rows separate strokes that faded during scaling.
        private int? ReadCompact(Bitmap frame, Rectangle area, double scale)
        {
            if (scale < .59)
            {
                // At half scale the stroke width is less than a pixel. Require
                // agreement across two aspect ratios and at least two filters each.
                var first = ReadRows(frame, area, narrow, NarrowFilters, ref narrowSheet, 2);
                if (!first.HasValue) return null;
                var second = ReadRows(frame, area, taller, NarrowFilters, ref tallerSheet, 2);
                return first == second ? first : null;
            }
            return ReadRows(frame, area, compact, Filters, ref sheet, 3);
        }

        private int? ReadRows(Bitmap frame, Rectangle area, Bitmap size, int[] filters, ref byte[] page, int minimum)
        {
            var gray = Prepare(frame, area, size, 0);
            // With very little contrast the same narrow digit can be
            // misread consistently even after independent enlargements.
            if (filters == NarrowFilters && !Array.Exists(gray, p => p < 80)) return null;
            const int pad = 9;
            int rows = filters.Length;
            int width = size.Width, pitch = size.Height + 2*pad;
            if (page == null) page = new byte[width*pitch*rows];
            for (int i = 0; i < page.Length; ++i) page[i] = 255;

            for (int row = 0; row < rows; ++row)
            {
                int start = width*(row*pitch+pad);
                int filter = filters[row];
                if (filter == 0) { Buffer.BlockCopy(gray, 0, page, start, gray.Length); continue; }
                if (filter > 0)
                {
                    int cutoff = 255-filter;
                    for (int i = 0; i < gray.Length; ++i)
                        page[start+i] = gray[i] > cutoff ? (byte)255 : (byte)0;
                    continue;
                }
                int radius = -filter;
                int border = filters == NarrowFilters ? 9 : 6;
                for (int i = 0; i < gray.Length; ++i)
                {
                    int value = gray[i];
                    if (i >= width*border && i < gray.Length-width*border && i%width >= radius && i%width < width-radius)
                        value += (4*value-gray[i-radius]-gray[i+radius]-gray[i-radius*width]-gray[i+radius*width])/3;
                    page[start+i] = (byte)Math.Max(0, Math.Min(255, value));
                }
            }

            var result = ocr.Recognize(page, width, pitch*rows);
            int? valueRead = null;
            var accepted = new string[rows];
            int votes = 0;
            string firstFraction = null;
            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0) continue;
                var first = line.Words[0].BoundingRect;
                int row = (int)(first.Y + first.Height/2) / pitch;
                if (row < 0 || row >= rows) continue;
                string text = line.Text.Replace(" ", "").Replace('.', ',');
                int? current = Parse(text);
                if (!current.HasValue) continue;
                if (valueRead.HasValue && valueRead != current) return null;
                if (firstFraction == null) firstFraction = text;
                if (filters == NarrowFilters && firstFraction != text) return null;
                valueRead = current;
                accepted[row] = text;
                int count = 0;
                foreach (string candidate in accepted)
                    if (candidate == text) ++count;
                votes = Math.Max(votes, count);
            }
            return votes >= minimum ? valueRead : null;
        }

        private int? ReadAt(Bitmap frame, Rectangle area, Bitmap crop, int threshold)
        {
            var result = ocr.Recognize(Prepare(frame, area, crop, threshold), crop.Width, crop.Height);
            return result.Lines.Count == 1 ? Parse(result.Lines[0].Text.Replace(" ", "").Replace('.', ',')) : null;
        }

        private static unsafe byte[] Prepare(Bitmap frame, Rectangle area, Bitmap crop, int threshold)
        {
            var bounds = new Rectangle(Point.Empty, crop.Size);
            using (var g = Graphics.FromImage(crop))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(frame, bounds, area, GraphicsUnit.Pixel);
            }
            byte[] pixels = new byte[bounds.Width*bounds.Height];
            BitmapData data = crop.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                int index = 0;
                for (int y = 0; y < bounds.Height; ++y)
                {
                    byte* p = (byte*)data.Scan0 + y*data.Stride;
                    for (int x = 0; x < bounds.Width; ++x, p += 4)
                    {
                        // White numbers stay bright on all channels. Suppress
                        // green fill, shadows and saturated colors behind the HUD.
                        int v = Math.Min(p[0], Math.Min(p[1], p[2]));
                        pixels[index++] = (byte)(threshold == 0 ? 255 - v : v < threshold ? 255 : 0);
                    }
                }
            }
            finally { crop.UnlockBits(data); }

            return pixels;
        }

        private static int? Parse(string text)
        {
            var match = Fraction.Match(text);
            int current;
            if (!match.Success || !int.TryParse(match.Groups[1].Value.Replace(",", ""), out current)) return null;
            return current;
        }
    }
}
