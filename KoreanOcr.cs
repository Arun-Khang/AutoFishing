using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using System.Threading;
using AsyncStatus = Windows.Foundation.AsyncStatus;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace PointKey
{
    // Invoke from one background worker. The OCR engine and the full-frame
    // conversion buffer are reused for subsequent captures in that worker.
    internal sealed class KoreanOcr
    {
        private const string Notice = "생명의기운이부족합니다";
        private OcrEngine engine;
        internal Rectangle LastHit { get; private set; }
        private byte[] gray;

        public static bool Available
        {
            get
            {
                try { return OcrEngine.IsLanguageSupported(new Language("ko")); }
                catch (Exception) { return false; }
            }
        }

        public bool Insufficient(Bitmap frame)
        {
            LastHit = Rectangle.Empty;
            if (frame == null) throw new ArgumentNullException("frame");
            EnsureReady(frame.Width, frame.Height);

            int pixels = checked(frame.Width * frame.Height);
            if (gray == null || gray.Length != pixels) gray = new byte[pixels];
            Convert(frame, gray, 0);
            var retry = new List<Rectangle>();
            Rectangle isolated = IsolatedText(gray, frame.Width);
            if (isolated.IsEmpty)
            {
                if (Read(frame, gray, retry)) return true;
            }
            else
            {
                isolated.Inflate(8, 5);
                isolated.Intersect(new Rectangle(Point.Empty, frame.Size));
                retry.Add(isolated);
            }
            foreach (Rectangle area in retry)
            {
                // Reread small labels with different pixel phases. An approximate
                // string is only a hint for where to look, never grounds to stop.
                if (Enlarged(frame, area, 2f, 0) ||
                    Enlarged(frame, area, 3f, 84) ||
                    Enlarged(frame, area, 2f, 0, InterpolationMode.NearestNeighbor) ||
                    Enlarged(frame, area, 2.5f, 110, InterpolationMode.Bilinear)) return true;
            }
            return false;
        }

        // If all visible ink is confined to one short band on a dark screen,
        // avoid skew estimation on a mostly empty multi-megapixel image.
        private static Rectangle IsolatedText(byte[] pixels, int width)
        {
            int left = width, right = -1, top = Int32.MaxValue, bottom = -1;
            for (int i = 0; i < pixels.Length; ++i)
            {
                if (pixels[i] > 150) continue;
                int y = i / width, x = i - y * width;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = y;
                if (right - left > 720 || bottom - top > 64) return Rectangle.Empty;
            }
            return right - left < 60 || bottom - top < 6 ? Rectangle.Empty :
                Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }

        private bool Enlarged(Bitmap frame, Rectangle area, float factor, int cutoff,
            InterpolationMode mode = InterpolationMode.HighQualityBicubic)
        {
            using (var bitmap = new Bitmap((int)(area.Width * factor), (int)(area.Height * factor),
                PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.InterpolationMode = mode;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(frame, new Rectangle(Point.Empty, bitmap.Size), area, GraphicsUnit.Pixel);
                }
                var pixels = new byte[bitmap.Width * bitmap.Height];
                Convert(bitmap, pixels, cutoff);
                if (!Read(bitmap, pixels, null)) return false;
                Rectangle box = LastHit;
                LastHit = new Rectangle(area.X+(int)(box.X/factor),area.Y+(int)(box.Y/factor),
                    Math.Max(1,(int)(box.Width/factor)),Math.Max(1,(int)(box.Height/factor)));
                return true;
            }
        }

        private static unsafe void Convert(Bitmap bitmap, byte[] dst, int cutoff)
        {
            PixelFormat format = bitmap.PixelFormat == PixelFormat.Format32bppRgb
                ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
            BitmapData data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, format);
            try
            {
                int w = bitmap.Width, h = bitmap.Height;
                fixed (byte* baseAddress = dst)
                {
                    for (int y = 0; y < h; y++)
                    {
                        byte* row = (byte*)data.Scan0 + data.Stride * y;
                        byte* output = baseAddress + y * w;
                        for (int x = 0; x < w; x++, row += 4)
                        {
                            // Red, gold and white lettering should all be high contrast.
                            int v = Math.Max(row[0], Math.Max(row[1], row[2]));
                            output[x] = cutoff == 0 ? (byte)(255 - v) : v < cutoff ? (byte)255 : (byte)0;
                        }
                    }
                }
            }
            finally { bitmap.UnlockBits(data); }
        }

        private void EnsureReady(int width, int height)
        {
            if (engine == null) engine = OcrEngine.TryCreateFromLanguage(new Language("ko"));
            if (engine == null)
                throw new InvalidOperationException("한국어 문자 인식 기능을 사용할 수 없습니다. Windows의 한국어 OCR 설치 상태를 확인해 주세요.");
            if (width > OcrEngine.MaxImageDimension || height > OcrEngine.MaxImageDimension)
                throw new InvalidOperationException("대상 창이 Windows 문자 인식의 최대 크기를 초과했습니다.");
        }

        internal OcrResult Recognize(byte[] pixels, int width, int height)
        {
            EnsureReady(width, height);
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                using (var software = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),
                    BitmapPixelFormat.Gray8, width, height, BitmapAlphaMode.Ignore))
                {
                    var task = engine.RecognizeAsync(software);
                    // The caller is an MTA worker. No continuation depends on the UI context.
                    while (task.Status == AsyncStatus.Started) Thread.Sleep(2);

                    try { return task.GetResults(); }
                    finally { task.Close(); }
                }
            }
        }

        private bool Read(Bitmap image, byte[] pixels, List<Rectangle> retry)
        {
            OcrResult result = Recognize(pixels, image.Width, image.Height);
            var lines = result.Lines;
            for (int i = 0; i < lines.Count; i++)
            {
                string text = Compact(lines[i].Text);
                bool exact = text == Notice;
                if (!exact && (retry == null || retry.Count >= 4 || !Candidate(text))) continue;
                Rectangle bounds = Bounds(lines[i]);
                if (bounds.IsEmpty || HasNeighbor(lines, i, bounds)) continue;
                if (!exact && (bounds.Width > 720 || bounds.Height > 64)) continue;
                // OCR reports positions in the deskewed image.
                double angle = (result.TextAngle ?? 0) * Math.PI / 180.0;
                double cx = bounds.Left + bounds.Width * .5 - image.Width * .5;
                double cy = bounds.Top + bounds.Height * .5 - image.Height * .5;
                bounds.Offset((int)Math.Round(cx * (Math.Cos(angle) - 1) - cy * Math.Sin(angle)),
                    (int)Math.Round(cx * Math.Sin(angle) + cy * (Math.Cos(angle) - 1)));
                if (exact)
                {
                    bounds.Intersect(new Rectangle(Point.Empty,image.Size));
                    if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                    LastHit = bounds;
                    return true;
                }
                bounds.Inflate(Math.Max(8, bounds.Height / 2), Math.Max(5, bounds.Height / 3));
                bounds.Intersect(new Rectangle(Point.Empty, image.Size));
                if (bounds.Width > 0 && bounds.Height > 0) retry.Add(bounds);
            }
            return false;
        }

        private static string Compact(string text)
        {
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
                if (!Char.IsWhiteSpace(c) && !Char.IsPunctuation(c)) builder.Append(c);
            return builder.ToString();
        }

        private static bool Candidate(string text)
        {
            if (text.Length < Notice.Length - 3 || text.Length > Notice.Length + 2) return false;
            int matchingPairs = 0;
            for (int i = 0; i < Notice.Length - 1; i++)
                if (text.IndexOf(Notice.Substring(i, 2), StringComparison.Ordinal) >= 0) matchingPairs++;
            return matchingPairs >= 4;
        }

        private static Rectangle Bounds(OcrLine line)
        {
            Rectangle total = Rectangle.Empty;
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                var rect = Rectangle.FromLTRB((int)r.X, (int)r.Y,
                    (int)Math.Ceiling(r.X + r.Width), (int)Math.Ceiling(r.Y + r.Height));
                total = total.IsEmpty ? rect : Rectangle.Union(total, rect);
            }
            return total;
        }

        // Colored sender names can be split into a separate OCR line.
        private static bool HasNeighbor(IReadOnlyList<OcrLine> lines, int current, Rectangle bounds)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (i == current) continue;
                Rectangle other = Bounds(lines[i]);
                int overlap = Math.Min(bounds.Bottom, other.Bottom) - Math.Max(bounds.Top, other.Top);
                if (overlap < Math.Max(1, Math.Min(bounds.Height, other.Height) / 2)) continue;
                int gap = Math.Max(other.Left - bounds.Right, bounds.Left - other.Right);
                if (gap < bounds.Height * 3) return true;
            }
            return false;
        }
    }
}

