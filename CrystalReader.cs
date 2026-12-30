using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text.RegularExpressions;

namespace PointKey
{
    // All locations are offsets into one game-client snapshot. This class
    // never takes a screenshot, sends input or reads the clipboard.
    internal sealed class CrystalReader : IDisposable
    {
        private readonly KoreanOcr ocr = new KoreanOcr();
        private readonly Bitmap icon = Reference("SearchIcon.png");
        private readonly Bitmap placeholder = Reference("SearchField.png");

        private static Bitmap Reference(string name)
        {
            using (Stream s = typeof(CrystalReader).Assembly.GetManifestResourceStream(name))
            using (var image = new Bitmap(s)) return new Bitmap(image);
        }

        public void Dispose()
        {
            icon.Dispose();
            placeholder.Dispose();
        }

        private sealed unsafe class View : IDisposable
        {
            private readonly Bitmap image;
            private readonly BitmapData bits;
            internal readonly int Width, Height, Pitch;
            internal readonly int* Data;
            internal View(Bitmap frame)
            {
                image = frame;
                Width = image.Width;
                Height = image.Height;
                var format = frame.PixelFormat == PixelFormat.Format32bppRgb
                    ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
                bits = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, format);
                Data = (int*)bits.Scan0;
                Pitch = bits.Stride / 4;
            }
            public void Dispose() { image.UnlockBits(bits); }
        }

        private static bool Brass(int c)
        {
            int r = c >> 16 & 255, g = c >> 8 & 255, b = c & 255;
            return r >= 115 && r - b >= 12 && g - b >= 2 && r - g >= 1 && r - g <= 37;
        }

        // Locate opposite edges of the ring. Match the stem and square
        // button border as well, since the results window has a wide button.
        internal bool AmbiguousIcon { get; private set; }
        internal unsafe Rectangle FindIcon(Bitmap frame)
        {
            AmbiguousIcon = false;
            Rectangle best = Rectangle.Empty;
            double score = .71;
            using (var v = new View(frame))
            using (var t = new View(icon))
            for (int y = 12; y < v.Height - 14; ++y)
            {
                int* row = v.Data + y*v.Pitch;
                for (int left = 9; left < v.Width - 17; ++left)
                {
                    if (!Brass(row[left]) || Brass(row[left-1])) continue;
                    for (int right = left+8; right <= Math.Min(left+38,v.Width-9); ++right)
                    {
                        if (!Brass(row[right]) || Brass(row[right-1])) continue;
                        int middle = (left+right)/2;
                        int bg = row[middle];
                        if ((bg & 255) - (bg >> 16 & 255) < 11 || (bg >> 8 & 255) > 100) continue;
                        for (int step = -2; step <= 2; ++step)
                        {
                            double scale = (right-left+step*.5)/18;
                            int x = (int)Math.Round(middle - 25.5*scale);
                            int adjust = scale < .65 ? 1 : 0;
                            for (int dy=-adjust; dy<=adjust; ++dy)
                            for (int dx=-1; dx<=1; ++dx)
                            {
                                int top = (int)Math.Round(y - 24.5*scale)+dy;
                                var box = new Rectangle(x+dx,top,Round(55*scale),Round(53*scale));
                                if (box.X < -1 || top < -1 || box.Right > v.Width || box.Bottom > v.Height+1) continue;
                                int outside = 0, edgeLimit = scale < .65 ? 38 : 33;
                                for (int j=12; j<=40; j+=7)
                                {
                                    int* check = v.Data+(top+Round(j*scale))*v.Pitch;
                                    if ((check[box.X+Round(3*scale)] >> 8 & 255)<edgeLimit) ++outside;
                                    if ((check[box.Right-Round(3*scale)] >> 8 & 255)<edgeLimit) ++outside;
                                }
                                if (outside<8) continue;
                                double fit = Similarity(v,t,box,new Rectangle(5,5,45,43),2,63);
                                // At half size, recheck close candidates with all template pixels.
                                if (scale < .65 && fit >= .65 && fit < .71)
                                    fit = Similarity(v,t,box,new Rectangle(5,5,45,43),1,63);
                                if (fit < .71) continue;
                                if (!best.IsEmpty && !best.Contains(middle,y))
                                {
                                    AmbiguousIcon = true;
                                    return Rectangle.Empty;
                                }
                                if (fit <= score) continue;
                                score = fit;
                                best = Rectangle.Intersect(box,new Rectangle(Point.Empty,frame.Size));
                            }
                        }
                    }
                }
            }
            return best;
        }

        // Only revalidate a previously identified square button. Hover may
        // brighten its face and frame independently, hiding the brass colors.
        internal unsafe Rectangle FindIconAtHover(Bitmap frame, Rectangle confirmed)
        {
            var bounds = new Rectangle(Point.Empty,frame.Size);
            if (!bounds.Contains(confirmed) || confirmed.Width < 22 || confirmed.Height < 21 ||
                confirmed.Width > 120 || confirmed.Height > 118) return Rectangle.Empty;

            // Regions in the 55 x 53 SearchIcon reference. The wide search
            // button in the results window has the same lens but no side rails.
            var ring = Rectangle.FromLTRB(12,11,40,38);
            var handle = Rectangle.FromLTRB(31,30,42,41);
            var border = Rectangle.FromLTRB(2,2,53,52);
            int[] sizes = { 0, -1, 1, -2, 2 };
            using (var v = new View(frame))
            using (var t = new View(icon))
            foreach (int dw in sizes)
            foreach (int dh in sizes)
            for (int dy = -1; dy <= 1; ++dy)
            for (int dx = -1; dx <= 1; ++dx)
            {
                // Account only for rounding in the scale estimated by FindIcon.
                var box = new Rectangle(confirmed.X+dx-dw/2,confirmed.Y+dy-dh/2,
                                        confirmed.Width+dw,confirmed.Height+dh);
                if (!bounds.Contains(box)) continue;
                if (HoverCorrelation(v,t,box,ring,false) >= .78 &&
                    HoverCorrelation(v,t,box,handle,false) >= .66 &&
                    HoverCorrelation(v,t,box,border,true) >= .67) return confirmed;
            }
            return Rectangle.Empty;
        }

        // Normalized correlation removes a uniform brightness change. Require
        // actual contrast in each region, ignoring the lower-right cursor area.
        private static unsafe double HoverCorrelation(View v, View t, Rectangle box, Rectangle region, bool border)
        {
            double sx=0, sy=0, xx=0, yy=0, xy=0;
            int n=0;
            for (int y=region.Top; y<region.Bottom; ++y)
            for (int x=region.Left; x<region.Right; ++x)
            {
                if (x>=37 && y>=36) continue;
                if (border && x>=8 && x<=46 && y>=8 && y<=45) continue;
                int ix = box.X+(2*x+1)*box.Width/(2*t.Width);
                int iy = box.Y+(2*y+1)*box.Height/(2*t.Height);
                double p = v.Data[iy*v.Pitch+ix] >> 8 & 255;
                double q = t.Data[y*t.Pitch+x] >> 8 & 255;
                ++n; sx+=p; sy+=q; xx+=p*p; yy+=q*q; xy+=p*q;
            }
            double a = n*xx-sx*sx, b=n*yy-sy*sy;
            return a>n*n*80 && b>0 ? (n*xy-sx*sy)/Math.Sqrt(a*b) : 0;
        }

        private static int Round(double value) { return (int)Math.Round(value); }

        // Compare just the useful pixels, independently of the rest of the HUD.
        private static unsafe double Similarity(View v, View t, Rectangle box, Rectangle region, int step, int baseline)
        {
            double a = 0, b = 0;
            for (int y = region.Top; y < region.Bottom; y += step)
            {
                int iy = box.Y + (2*y+1)*box.Height/(2*t.Height);
                if ((uint)iy >= (uint)v.Height) return 0;
                for (int x = region.Left; x < region.Right; x += step)
                {
                    int ix = box.X + (2*x+1)*box.Width/(2*t.Width);
                    if ((uint)ix >= (uint)v.Width) return 0;
                    int p = (v.Data[iy*v.Pitch+ix] >> 8 & 255) - baseline;
                    int q = (t.Data[y*t.Pitch+x] >> 8 & 255) - baseline;
                    a += p*q;
                    b += p*p+q*q;
                }
            }
            return b > 0 ? 2*a/b : 0;
        }

        private static bool FieldBackground(int c)
        {
            int r = c >> 16 & 255, g = c >> 8 & 255, b = c & 255;
            return (uint)(r-21) <= 41 && (uint)(g-r-1) < 7 && (uint)(b-g-1) < 10;
        }

        // A long horizontal strip of the input background localizes the field
        // before OCR. Only the pre-click check can supply an I-beam location.
        private unsafe List<Rectangle> Fields(Bitmap frame, bool entered, bool allowBlank = false,
                                              Rectangle cursor = default(Rectangle))
        {
            var found = new List<Rectangle>();
            using (var view = new View(frame))
            // On a reduced HUD the only uninterrupted strip can be one pixel high.
            for (int y = 0; y < view.Height; y += (view.Height < 1100 ? 1 : 2))
            {
                int* row = view.Data + y*view.Pitch;
                for (int i = 0; i < view.Width; ++i)
                {
                    if (!FieldBackground(row[i])) continue;
                    int first = i;
                    while (i < view.Width && (FieldBackground(row[i]) || cursor.Contains(i,y))) ++i;
                    int width = i-first;
                    if (width < 120 || width > 1120) continue;
                    int middle = first + width*4/5, top = y, bottom = y+1;
                    while (top>0 && y-top<90 && FieldBackground(view.Data[(top-1)*view.Pitch+middle])) --top;
                    while (bottom<view.Height && bottom-top<=90 && FieldBackground(view.Data[bottom*view.Pitch+middle])) ++bottom;
                    int h = bottom-top;
                    if (h < 14 || h > 82 || (y > top+h/4 && y < bottom-h/4)) continue;
                    double aspect = width/(double)h;
                    // The provided placeholder is a tightly cropped fragment.
                    bool fragment = !entered && aspect >= 4.7 && aspect < 6;
                    if (!fragment && (aspect < 11 || aspect > 21)) continue;
                    double scale = fragment ? width/(double)placeholder.Width : width/516.0;
                    var field = new Rectangle(first+Round((fragment ? 2 : 3)*scale),
                        (top+bottom)/2-Round(9*scale),Round(132*scale),Round(18*scale));
                    // Long dark game panels are common. Only keep candidates with
                    // substantial neutral lettering in the expected location.
                    if (field.Left < 0 || field.Top < 0 || field.Right > view.Width || field.Bottom > view.Height) continue;
                    int ink = 0;
                    for (int j=field.Top; j<field.Bottom; j+=2)
                    for (int x=field.Left; x<field.Right; x+=2)
                    {
                        int c = view.Data[j*view.Pitch+x];
                        if ((c >> 16 & 255) > 100 && Math.Abs((c >> 16 & 255)-(c & 255))<20) ++ink;
                    }
                    // A focused box can hide the hint and have no text at all.
                    // For the key guard require its magnifier, not the text.
                    if (!allowBlank && ink*60 < field.Width*field.Height) continue;
                    if (found.Exists(delegate(Rectangle r) { return r.Contains(field.X+field.Width/2,field.Y+field.Height/2); })) continue;
                    found.Add(field);
                    if (!allowBlank && found.Count > 16) return new List<Rectangle>();
                }
            }
            return found;
        }

        // A small grey hint is often indistinct for OCR. Compare the shape
        // of the lettering at the displayed size, allowing rounding at subpixel
        // scale. Subtract the means so a brighter hovered field still matches.
        private unsafe bool SmallHint(Bitmap frame, Rectangle field)
        {
            if (field.Width >= 130 || field.Width < 62) return false;
            using (var image = new View(frame))
            foreach (int dw in new[] { 0, -1, 1, -2, 2 })
            {
                double scale = (field.Width+dw)/132.0;
                int w = Round(placeholder.Width*scale), h = Round(placeholder.Height*scale);
                using (var scaled = new Bitmap(w,h))
                {
                    using (var g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(placeholder,new Rectangle(0,0,w,h),new Rectangle(Point.Empty,placeholder.Size),GraphicsUnit.Pixel);
                    }
                    using (var t = new View(scaled))
                    for (int dy=-2; dy<=2; ++dy)
                    for (int dx=-4; dx<=4; ++dx)
                    {
                        int left = field.X-Round(2*scale)+dx, top = field.Y-Round(10*scale)+dy;
                        int x0 = Round(2*scale), x1 = Round(134*scale);
                        int y0 = Round(9*scale), y1 = Round(28*scale);
                        if (left+x0 < 0 || top+y0 < 0 || left+x1 > image.Width || top+y1 > image.Height) continue;
                        double xx=0, yy=0, xy=0, sx=0, sy=0;
                        for (int y=y0; y<y1; ++y)
                        for (int x=x0; x<x1; ++x)
                        {
                            int p = image.Data[(y+top)*image.Pitch+x+left] >> 8 & 255;
                            int q = t.Data[y*t.Pitch+x] >> 8 & 255;
                            xx+=p*p; yy+=q*q; xy+=p*q; sx+=p; sy+=q;
                        }
                        int n = (x1-x0)*(y1-y0);
                        if (n*xy-sx*sy > .75*Math.Sqrt((n*xx-sx*sx)*(n*yy-sy*sy))) return true;
                    }
                }
            }
            return false;
        }

        internal Rectangle FindField(Bitmap frame)
        {
            return FindField(frame, false);
        }

        private Rectangle FindField(Bitmap frame, bool requireButton, Rectangle cursor = default(Rectangle))
        {
            Rectangle result = Rectangle.Empty;
            foreach (Rectangle field in Fields(frame,false,false,cursor))
            {
                if (requireButton && !HasButton(frame,field)) continue;
                var text = Relative(field,-3,-6,158,30);
                if (!SmallHint(frame,field) && !Matches(frame,text,"아이템이름검색",false))
                {
                    using (var view = new View(frame))
                    using (var t = new View(placeholder))
                        if (Similarity(view,t,Relative(field,-2,-10,196,37),
                            new Rectangle(2,9,132,19),1,27) < .88) continue;
                }
                if (!result.IsEmpty) return Rectangle.Empty;
                result = field;
            }
            return result;
        }

        internal Rectangle InputField(Bitmap frame)
        {
            return FindField(frame, true);
        }

        // A software cursor over the grey hint may hide the text we verify.
        // Re-find the unique empty field and its button on each snapshot, then
        // use a patch of the same input away from both text and clear button.
        internal unsafe Rectangle InputClickArea(Bitmap frame, Rectangle confirmed)
        {
            if (confirmed.IsEmpty) return Rectangle.Empty;
            var hit = Relative(confirmed,195,3,36,12);
            if (!new Rectangle(Point.Empty,frame.Size).Contains(hit)) return Rectangle.Empty;
            // A thin I-beam can split every background scan line of the
            // smallest field. Allow only that narrow gap, never over the text.
            var cursor = new Rectangle(hit.Left+hit.Width/2-5,confirmed.Top-14,11,confirmed.Height+28);
            Rectangle current = FindField(frame,true,cursor);
            if (current.IsEmpty || Math.Abs(current.X-confirmed.X)>3 || Math.Abs(current.Y-confirmed.Y)>3 ||
                Math.Abs(current.Width-confirmed.Width)>Math.Max(2, Round(confirmed.Width*.02)) ||
                Math.Abs(current.Height-confirmed.Height)>2) return Rectangle.Empty;
            int background = 0;
            using (var v = new View(frame))
            for (int y=hit.Top; y<hit.Bottom; ++y)
            for (int x=hit.Left; x<hit.Right; ++x)
                if (FieldBackground(v.Data[y*v.Pitch+x])) ++background;
            return background*2 > hit.Width*hit.Height ? hit : Rectangle.Empty;
        }

        internal Rectangle FindEnteredField(Bitmap frame)
        {
            Rectangle result = Rectangle.Empty;
            foreach (Rectangle field in Fields(frame,true))
            {
                if (!HasSearch(frame,field)) continue;
                if (!result.IsEmpty) return Rectangle.Empty;
                result = field;
            }
            return result;
        }

        private static Rectangle Relative(Rectangle field, int x, int y, int width, int height)
        {
            double s = field.Width / 132.0;
            return new Rectangle(field.X+Round(x*s),field.Y+Round(y*s),Round(width*s),Round(height*s));
        }

        private bool HasButton(Bitmap frame, Rectangle field)
        {
            if (field.Width < 62 || field.Width > 285 || field.Height < 8) return false;
            // A search row has a second, wide magnifier button to the right.
            // This also distinguishes the pre-existing query from any item label.
            Rectangle lens = Relative(field,539,-20,55,53);
            if (!new Rectangle(Point.Empty,frame.Size).Contains(lens)) return false;
            bool found = false;
            using (var view = new View(frame))
            using (var t = new View(icon))
            for (int dy=-4; dy<=4 && !found; ++dy)
            for (int dx=-10; dx<=10 && !found; ++dx)
            {
                var candidate = lens;
                candidate.Offset(dx,dy);
                found = Similarity(view,t,candidate,new Rectangle(12,11,32,32),1,60) > .60;
                if (!found && field.Width < 80)
                {
                    candidate.Width++;
                    candidate.Height++;
                    found = Similarity(view,t,candidate,new Rectangle(12,11,32,32),1,60) > .60;
                }
            }
            return found;
        }

        internal bool HasSearch(Bitmap frame, Rectangle field)
        {
            return HasButton(frame,field) && Matches(frame,Relative(field,-3,-5,171,28),"생명의결정",false);
        }

        // An unrelated query may already be on screen. Never overwrite it.
        internal bool SearchOpen(Bitmap frame)
        {
            foreach (Rectangle field in Fields(frame,true,true))
                if (HasButton(frame,field)) return true;
            return false;
        }

        // The non-editable help sentence between the title bar and the input.
        // Require the wide magnifier and text on a dark strip at the same
        // scale. Never target the title, close button, field, or item rows.
        internal unsafe Rectangle FocusReleaseArea(Bitmap frame, Rectangle field)
        {
            if (!HasButton(frame,field)) return Rectangle.Empty;
            var strip = Relative(field,96,-49,392,24);
            var hit = Relative(field,264,-44,36,14);
            if (!new Rectangle(Point.Empty,frame.Size).Contains(strip) || !strip.Contains(hit) ||
                hit.Bottom >= field.Top || hit.Width < 5 || hit.Height < 3) return Rectangle.Empty;
            int dark=0, white=0, zones=0;
            using (var v = new View(frame))
            for (int y=strip.Top; y<strip.Bottom; ++y)
            for (int x=strip.Left; x<strip.Right; ++x)
            {
                int c = v.Data[y*v.Pitch+x], r=c>>16 & 255, g=c>>8 & 255, b=c&255;
                if (r<72 && g<75 && b<85) ++dark;
                if (r>112 && g>112 && b>112 && Math.Abs(r-b)<30)
                {
                    ++white;
                    zones |= 1 << (3*(x-strip.Left)/strip.Width);
                }
            }
            int pixels = strip.Width*strip.Height;
            return zones==7 && dark*2>pixels && white*30>pixels ? hit : Rectangle.Empty;
        }

        internal Rectangle RefreshButton(Bitmap frame, Rectangle field)
        {
            // Keep the cursor on the right side of the wide button so that it
            // cannot obscure the magnifier used for the pre-click check.
            return HasSearch(frame,field) ? Relative(field,585,9,8,8) : Rectangle.Empty;
        }

        private bool Matches(Bitmap frame, Rectangle crop, string expected, bool cyan)
        {
            if (Read(frame,crop,2,cyan) == expected || Read(frame,crop,3,cyan) == expected) return true;
            if (crop.Height >= 25) return false;
            return Read(frame,crop,4,cyan)==expected || Read(frame,crop,5,cyan)==expected || Read(frame,crop,7,cyan)==expected;
        }

        private unsafe string Read(Bitmap frame, Rectangle crop, int scale, bool cyan, bool boost = false)
        {
            crop.Intersect(new Rectangle(Point.Empty,frame.Size));
            if (crop.Width < 24 || crop.Height < 8) return "";
            using (var b = new Bitmap(crop.Width*scale+32,crop.Height*scale+32, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.Clear(Color.FromArgb(24,26,30));
                    g.DrawImage(frame,new Rectangle(16,16,crop.Width*scale,crop.Height*scale),crop,GraphicsUnit.Pixel);
                }
                var pixels = new byte[b.Width*b.Height];
                using (var view = new View(b))
                for (int y=0; y<view.Height; ++y)
                for (int x=0; x<view.Width; ++x)
                {
                    int c = view.Data[y*view.Pitch+x], red = c >> 16 & 255;
                    if (boost) red = Math.Min(255,Math.Max(0,(red-50)*3));
                    pixels[y*view.Width+x] = (byte)(255-(cyan ? Math.Max(0,(c & 255)-red) : red));
                }
                return Regex.Replace(ocr.Recognize(pixels,b.Width,b.Height).Text,@"\s+","");
            }
        }

        // Cyan suffix ink rejects a bound entry even if OCR drops "(귀속)".
        // Also require the saturated green item, not the faded bound variant.
        private static unsafe bool Unbound(Bitmap frame, Rectangle field, int row)
        {
            Rectangle item = Relative(field,0,47+row,54,54);
            Rectangle suffix = Relative(field,166,50+row,64,22);
            var full = new Rectangle(Point.Empty,frame.Size);
            if (!full.Contains(item) || !full.Contains(suffix)) return false;
            using (var view = new View(frame))
            {
                int green = 0;
                for (int y = item.Top; y < item.Bottom; ++y)
                for (int x = item.Left; x < item.Right; ++x)
                {
                    int c = view.Data[y*view.Pitch+x], g = c >> 8 & 255;
                    if (g > 115 && g-(c & 255)>55 && g-(c >> 16 & 255)>24) ++green;
                }
                if (green*16 < item.Width*item.Height) return false;
                for (int y = suffix.Top; y < suffix.Bottom; ++y)
                for (int x = suffix.Left; x < suffix.Right; ++x)
                {
                    int c = view.Data[y*view.Pitch+x];
                    if ((c & 255)-(c >> 16 & 255)>115) return false;
                }
            }
            return true;
        }

        private static int? Quantity(string text)
        {
            // Antialiased grouping commas may look like dots. Still require
            // the multiplier and exactly three digits per group.
            var match = Regex.Match(text.Replace('.',','),@"^[xX×]([0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)$");
            int value;
            if (!match.Success || !int.TryParse(match.Groups[1].Value.Replace(",",""),out value)) return null;
            return value;
        }

        internal int? ReadCount(Bitmap frame, Rectangle field)
        {
            if (!HasSearch(frame,field)) return null;
            int? count = null;
            for (int row = 0; row < 140; row += 70)
            {
                if (!Unbound(frame,field,row)) continue;
                if (!Matches(frame,Relative(field,64,47+row,204,field.Width < 105 ? 31 : 27),"생명의결정",true)) continue;
                if (count.HasValue) return null;
                var crop = Relative(field,61,74+row,180,26);
                int? first = null;
                // At small sizes a softened multiplier can look like "1".
                // Retry with contrast enhancement, keeping two agreeing reads.
                bool small = crop.Height < 26;
                int[] scales = small ? new[] { 3, 4, 5, 6, 3, 5, 6 } : new[] { 2, 3, 4, 1 };
                for (int i = 0; i < scales.Length; ++i)
                {
                    int? found = Quantity(Read(frame,crop,scales[i],false,small && i >= 4));
                    if (!found.HasValue) continue;
                    if (first.HasValue && first != found) return null;
                    if (first.HasValue) { count = found; break; }
                    first = found;
                }
                if (!count.HasValue) return null;
            }
            return count;
        }
    }
}
