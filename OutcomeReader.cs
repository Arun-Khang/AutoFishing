using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace PointKey
{
    internal enum FishingOutcome { None, Failure, GreatSuccess }

    // One instance per background worker. Only small, isolated lines go
    // through Windows OCR. The input bitmap belongs to the caller.
    internal sealed class OutcomeReader
    {
        private readonly KoreanOcr ocr = new KoreanOcr();
        private const double MissionAspect = 5.5;
        private readonly bool includeMission;

        public OutcomeReader(bool includeMission = true)
        {
            this.includeMission = includeMission;
        }

        private byte[] tiles;
        private int[] queue;
        private int rotation;
        public int LabelCount { get; private set; }
        // The last confirmed position is a hint, never a replacement for OCR.
        // Keep tracking the line even if the reader skips it on this frame.
        public Rectangle MissionArea { get; set; }
        public bool MissionLinePresent { get; private set; }

        private struct Label
        {
            public Rectangle Bounds;
            public int Ink, Priority;
        }

        // Warm, white, cyan and green foreground. Separate masks keep red distinct
        // from a bright background and from differently colored chat text.
        private static int Ink(int c)
        {
            int r = c >> 16 & 255;
            int g = c >> 8 & 255, b = c & 255;
            if (b >= 184 && g >= 155 && b-r >= 58 && g-r >= 79 && b >= g-16) return 4;
            if (g >= 166 && g-r >= 45 && g-b >= 24) return 8;
            if (r < 137) return 0;
            // Avoid joining the message to a warm reflection or bright foam.
            // Saturated red can remain readable at a lower brightness.
            if ((r >= 201 || r-g >= 86) && r-b >= 48 && r+15 >= g) return 1;
            if (r >= 192 && g >= 160 && b >= 160 && Math.Abs(r-b) < 48 && Math.Abs(r-g) < 48) return 2;
            return 0;
        }

        // Additional mask for multi-color mission announcements. Only
        // long lines near the horizontal center can use this mask.
        private const int MixedInk = 16;
        private static bool Bright(int c)
        {
            return (c & 255) >= 226 || (c >> 8 & 255) >= 226 || (c >> 16 & 255) >= 226;
        }
        private static bool Matches(int c, int ink)
        {
            return ink == MixedInk ? Bright(c) : Ink(c) == ink;
        }

        internal FishingOutcome Find(Bitmap frame, out Rectangle hit, Rectangle searchPanel = default(Rectangle))
        {
            if (frame == null) throw new ArgumentNullException("frame");
            hit = Rectangle.Empty;
            int w = frame.Width, h = frame.Height;
            var fmt = frame.PixelFormat == PixelFormat.Format32bppRgb
                ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
            var bits = frame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, fmt);
            try
            {
                MissionLinePresent = false;
                var labels = Candidates(bits, w, h);
                // Static inventory lettering must not consume the short
                // result-check budget immediately before the second key.
                if (!searchPanel.IsEmpty)
                    labels.RemoveAll(a => searchPanel.Contains(a.Bounds.X+a.Bounds.Width/2,
                        a.Bounds.Y+a.Bounds.Height/2));
                labels.Sort((a, b) => a.Priority.CompareTo(b.Priority));
                LabelCount = labels.Count;
                // Keep the most likely notices on every frame. Rotate the
                // remaining budget so static HUD text cannot starve a label.
                int count = Math.Min(labels.Count, 7);
                int rest = Math.Max(1,labels.Count - 4);
                int offset = labels.Count > count ? rotation % rest : 0;
                rotation = (offset + 3) % rest;
                for (int pass = 0; pass < 3; ++pass)
                for (int i = 0; i < count; ++i)
                {
                    Label label = labels[i<4 ? i : 4 + (offset+i-4)%rest];
                    FishingOutcome result = Read(bits, label, pass);
                    if (result == FishingOutcome.None) continue;
                    hit = label.Bounds;
                    return result;
                }
                return FishingOutcome.None;
            }
            finally { frame.UnlockBits(bits); }
        }

        // Connected 4 x 3 tiles bridge the separate strokes of Hangul.
        // A one-tile border keeps all eight neighbors addressable.
        private unsafe List<Label> Candidates(BitmapData bits, int width, int height)
        {
            int pitch = (width + 3) / 4 + 2, count = checked(pitch * ((height + 2) / 3 + 2));
            if (tiles == null || tiles.Length != count)
            {
                tiles = new byte[count];
                queue = new int[count];
            }
            else Array.Clear(tiles, 0, count);
            for (int y = 0; y < height; ++y)
            {
                int* row = (int*)((byte*)bits.Scan0 + y * bits.Stride);
                int start = (1 + y / 3) * pitch + 1;
                for (int x = 0; x < width; ++x)
                {
                    int c = row[x];
                    if (includeMission && x >= width/3 && x < width-width/3 && Bright(c))
                        tiles[start + (x >> 2)] |= MixedInk;
                    if ((c >> 16 & 255) >= 137 || (c & 255) >= 184 || (c >> 8 & 255) >= 166)
                        tiles[start + (x >> 2)] |= (byte)Ink(c);
                }
            }
            var labels = new List<Label>();
            for (int seed = pitch + 1; seed < count - pitch; ++seed)
            while (tiles[seed] != 0)
            {
                int ink = tiles[seed] & -tiles[seed], clear = ~ink;
                int left = pitch, right = 0, top = count, bottom = 0;
                int n = 1;
                queue[0] = seed;
                tiles[seed] &= (byte)clear;
                for (int i = 0; i < n; ++i)
                {
                    int tile = queue[i], y = tile / pitch, x = tile - y * pitch;
                    left = Math.Min(x, left); right = Math.Max(x, right);
                    top = Math.Min(y, top); bottom = Math.Max(y, bottom);
                    for (int j = tile-pitch; j <= tile+pitch; j += pitch)
                    for (int k = j-1; k <= j+1; ++k)
                    {
                        if ((tiles[k] & ink) == 0) continue;
                        tiles[k] &= (byte)clear;
                        queue[n++] = k;
                    }
                }
                if (n < 6 || right-left > 120 || bottom-top > 32 || bottom-top < 2) continue;
                Rectangle patch = Rectangle.FromLTRB((left-1)*4, (top-1)*3,
                    Math.Min(right*4,width), Math.Min(bottom*3,height));
                if (patch.Width < 10 || patch.Width > patch.Height * 10) continue;
                Consider(bits, width, height, patch, ink, labels);
            }
            return labels;
        }

        private unsafe void Consider(BitmapData bits, int width, int height,
            Rectangle patch, int ink, List<Label> labels)
        {
            int top = height, bottom = -1, left = width, right = -1, pixels = 0;
            // A word space or the gap between two large glyphs can be wider
            // than the tile size. Join only ink on this same text baseline.
            patch = Rectangle.FromLTRB(patch.Left, Math.Max(0,patch.Top-2),
                patch.Right, Math.Min(height,patch.Bottom+2));
            foreach (Label label in labels)
                if (ink == label.Ink && label.Bounds.Contains(patch.Left + patch.Width/2,
                    patch.Top + patch.Height/2)) return;
            for (int side = -1; side <= 1; side += 2)
            {
                int edge = side < 0 ? patch.Left : patch.Right-1;
                for (int x = edge+side; x >= 0 && x < width && Math.Abs(x-edge) < patch.Height; x += side)
                {
                    if (x < patch.Right-10*patch.Height || x > patch.Left+10*patch.Height) return;
                    for (int y = patch.Top; y < patch.Bottom; ++y)
                    {
                        if (!Matches(((int*)((byte*)bits.Scan0 + y*bits.Stride))[x],ink)) continue;
                        edge = x;
                        break;
                    }
                }
                patch = side < 0 ? Rectangle.FromLTRB(edge,patch.Top,patch.Right,patch.Bottom) :
                    Rectangle.FromLTRB(patch.Left,patch.Top,edge+1,patch.Bottom);
            }
            // Large type can split a syllable into upper and lower components.
            int reach = Math.Max(3, patch.Height/4);
            for (int side = -1; side <= 1; side += 2)
            {
                int edge = side < 0 ? patch.Top : patch.Bottom-1;
                for (int y = edge+side; y >= 0 && y < height && Math.Abs(y-edge) <= reach; y += side)
                {
                    if (y < patch.Bottom-100 || y > patch.Top+100) return;
                    int* row = (int*)((byte*)bits.Scan0 + y * bits.Stride);
                    for (int x = patch.Left; x < patch.Right; ++x)
                        if (Matches(row[x],ink)) { edge = y; break; }
                }
                patch = side < 0 ? Rectangle.FromLTRB(patch.Left,edge,patch.Right,patch.Bottom) :
                    Rectangle.FromLTRB(patch.Left,patch.Top,patch.Right,edge+1);
            }
            for (int y = patch.Top; y < patch.Bottom; ++y)
            {
                int* row = (int*)((byte*)bits.Scan0 + y * bits.Stride);
                for (int x = patch.Left; x < patch.Right; ++x)
                {
                    if (!Matches(row[x],ink)) continue;
                    ++pixels;
                    left = Math.Min(left,x); right = Math.Max(right,x);
                    top = Math.Min(top,y); bottom = Math.Max(bottom,y);
                }
            }
            int h = bottom-top+1, w = right-left+1;
            if (h < 9 || w < h*1.35 || w > h*(includeMission ? 9.5 : 5.9) || pixels < w*h/18 || pixels > w*h*0.73) return;
            if (ink == MixedInk)
            {
                if (w < MissionAspect*h || left <= width/3 || right >= width-width/3-1) return;
                foreach (Label other in labels)
                    if (Math.Abs(other.Bounds.Left-left)<=2 && Math.Abs(other.Bounds.Right-right)<=3 &&
                        Math.Abs(other.Bounds.Top-top)<=2 && Math.Abs(other.Bounds.Bottom-bottom)<=3) return;
            }
            // Reject the suffix of a sentence or chat line, even if the sender
            // and the rest of the message were rendered in a different color.
            for (int side = -1; side <= 1; side += 2)
            {
                int edges = 0;
                for (int i = 1; i <= h*2; ++i)
                {
                    int x = side < 0 ? left-i : right+i;
                    if (x < 0 || x >= width) break;
                    int prev = -1;
                    for (int y = top; y <= bottom; ++y)
                    {
                        int c = ((int*)((byte*)bits.Scan0 + y * bits.Stride))[x];
                        int value = Math.Max((c >> 16 & 255), Math.Max(c >> 8 & 255, c & 255));
                        if (prev >= 0 && Math.Max(prev,value) >= 175 && Math.Abs(value-prev) >= 87) ++edges;
                        prev = value;
                    }
                }
                if (edges > 1.4*h) return;
            }
            int distance = Math.Abs(left+right-width) + Math.Abs(top+bottom-height);
            // Short, large HUD captions can crowd out a small centered mission.
            bool centeredMission = includeMission && w >= MissionAspect*h && Math.Abs(left+right-width) < width/4;
            int priority = distance/8 - (centeredMission ? height/2 : 0) - 20*Math.Min(h,48)
                - (w<3*h || w>=MissionAspect*h ? width/6 : 0);
            if (!MissionArea.IsEmpty && Math.Abs(left - MissionArea.X) <= h &&
                Math.Abs(top - MissionArea.Y) <= h && Math.Abs(MissionArea.Width-w) <= h &&
                Math.Abs(MissionArea.Height-h) <= Math.Max(4,h/3))
            {
                MissionLinePresent = true;
                priority -= height;
            }
            labels.Add(new Label { Bounds = new Rectangle(left,top,w,h), Ink = ink, Priority = priority });
        }

        private static int Strength(int c, int ink, bool isolate)
        {
            int r = c >> 16 & 255, g = c >> 8 & 255, b = c & 255;
            if (ink == MixedInk) return isolate && !Bright(c) ? 0 : Math.Max(r,Math.Max(g,b));
            if (isolate)
            {
                if (Ink(c) != ink) return 0;
                if (ink == 1) return r;
                if (ink == 4) return b;
                if (ink == 8) return g;
            }
            else
            {
                if (ink == 1) return Math.Max(0,r-b);
                if (ink == 4) return Math.Max(0,(g+b)/2-r);
                if (ink == 8) return Math.Max(0,g-r);
            }
            return Math.Min(r, Math.Min(g,b));
        }

        // Windows OCR often drops short words, so repeat failure labels on
        // one line. The longer mission message can be read as a single line.
        private unsafe FishingOutcome Read(BitmapData bits, Label label, int pass)
        {
            Rectangle r = label.Bounds;
            r.Inflate(1,1);
            r.Intersect(new Rectangle(0,0,bits.Width,bits.Height));
            bool isolate = pass != 1;
            bool longLine = includeMission && label.Bounds.Width >= MissionAspect * label.Bounds.Height;
            int h = longLine ? (pass == 0 ? 36 : pass == 1 ? 28 : 48) :
                (pass < 2 ? 36 : r.Height <= 17 ? 51 : 25);
            int w = (int)Math.Round(h * r.Width / (double)r.Height);
            int stride = (longLine ? 1 : 3) * (w + 16) + 16;
            byte[] data = new byte[stride * (h + 32)];
            for (int i = 0; i < data.Length; ++i) data[i] = 255;
            for (int y = 0; y < h; ++y)
            {
                double sy = Math.Max(0, (y+0.5)*r.Height/h-0.5);
                int iy = (int)sy;
                int* a = (int*)((byte*)bits.Scan0 + (r.Y+iy)*bits.Stride) + r.X;
                int* b = iy + 1 < r.Height ? a + bits.Stride/4 : a;
                double dy = sy-iy;
                for (int x = 0; x < w; ++x)
                {
                    double sx = Math.Max(0, (x+0.5)*r.Width/w-0.5);
                    int ix = (int)sx, j = Math.Min(ix+1,r.Width-1);
                    double dx = sx-ix;
                    double u = (1-dx)*Strength(a[ix],label.Ink,isolate) + dx*Strength(a[j],label.Ink,isolate);
                    double v = (1-dx)*Strength(b[ix],label.Ink,isolate) + dx*Strength(b[j],label.Ink,isolate);
                    int value = (int)((1-dy)*u+dy*v);
                    byte gray = (byte)(255-value);
                    int pos = (y+16)*stride + x+16;
                    data[pos] = gray;
                    if (!longLine) data[pos+w+16] = data[pos+2*(w+16)] = gray;
                }
            }
            var text = new StringBuilder();
            foreach (char c in ocr.Recognize(data, stride, h+32).Text)
            {
                if (Char.IsWhiteSpace(c) || c == '!' || c == '！' || c == '.' || c == ',') continue;
                text.Append(c);
            }
            string result = text.ToString();
            // Small fonts can merge the two strokes in 션 into 선. Allow only
            // this specific misread within the complete, isolated notice.
            if (longLine)
                return result == "길드미션달성" || result == "길드미선달성"
                    ? FishingOutcome.GreatSuccess : FishingOutcome.None;
            // One of the three failure copies can be dropped or misread.
            string expected = r.Width < 3*r.Height ? "실패" : "낚시실패";
            if (result == expected+expected) return FishingOutcome.Failure;
            int n = expected.Length;
            if (result.Length != 3*n) return FishingOutcome.None;
            int votes = 0;
            for (int i=0; i<3; ++i)
                if (String.CompareOrdinal(result,i*n,expected,0,n)==0) ++votes;
            return votes >= 2 ? FishingOutcome.Failure : FishingOutcome.None;
        }
    }
}
