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
        private static readonly Regex Fraction = new Regex(
            @"^(0|[1-9][0-9]{0,6}|[1-9][0-9]{0,2}(?:,[0-9]{3}){1,2})/([1-9][0-9]{3,5}|[1-9][0-9]{0,2},[0-9]{3})$",
            RegexOptions.CultureInvariant);
        internal Rectangle LastArea { get; private set; }

        public void Dispose()
        {
            small.Dispose();
            large.Dispose();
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
            int? a = ReadAt(frame, area, small, 0);
            int? b = ReadAt(frame, area, large, 128);
            if (!a.HasValue || a != b)
            {
                int? c = ReadAt(frame, area, large, 0);
                if (c.HasValue && (c == a || c == b)) a = c;
                else if (scale < 0.8 && !a.HasValue && !b.HasValue && !c.HasValue)
                {
                    // At small UI scales the faint stroke of the slash and
                    // rounded digits can disappear at the usual cutoff.
                    a = ReadAt(frame, area, small, 100);
                    if (!a.HasValue || a != ReadAt(frame, area, small, 110)) return null;
                }
                else return null;
            }
            LastArea = area;
            return a;
        }

        private unsafe int? ReadAt(Bitmap frame, Rectangle area, Bitmap crop, int threshold)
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

            var result = ocr.Recognize(pixels, bounds.Width, bounds.Height);
            if (result.Lines.Count != 1) return null;
            var text = result.Lines[0].Text.Replace(" ", "").Replace('.', ',');
            var match = Fraction.Match(text);
            int current;
            if (!match.Success || !int.TryParse(match.Groups[1].Value.Replace(",", ""), out current)) return null;
            return current;
        }
    }
}
