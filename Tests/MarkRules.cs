using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using PointKey;

// In-memory detector regression checks. No desktop capture or input.
internal static class MarkRules
{
    public static void Verify()
    {
        using (Bitmap mark = Samples.Mark())
        using (var frame = new Bitmap(96, 95))
        {
            var detector = new Exclamation(mark);
            WaterScenes.Verify(mark,detector);
            Rectangle hit;
            // Prior logs provide positions and sizes, not actual false-positive
            // pixels. The desktop profile now includes these sizes. Test a flat
            // glint and a complete glyph separately at each reported location.
            using (var client = new Bitmap(3200,1400))
            {
                foreach (var r in new[] { new Rectangle(1399,1174,8,33), new Rectangle(366,821,8,35) })
                {
                    using (var g = Graphics.FromImage(client))
                    {
                        g.Clear(Color.FromArgb(34,46,69));
                        using (var brush = new SolidBrush(Color.FromArgb(255,237,150))) g.FillRectangle(brush,r);
                    }
                    foreach (int t in new[] {80,90,95,100})
                        if (detector.TryFind(client,t,out hit)) throw new Exception("Gold glint accepted "+r);
                    using (var g = Graphics.FromImage(client))
                    {
                        g.Clear(Color.FromArgb(34,46,69));
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(mark,r,new Rectangle(Point.Empty,mark.Size),GraphicsUnit.Pixel);
                    }
                    if (!detector.TryFind(client,95,out hit) || !hit.IntersectsWith(r))
                        throw new Exception("Complete small signal missed "+r);
                    Console.WriteLine("PASS 3200x1400 rejected glint and found full mark "+r);
                }
            }
            foreach (int h in new[] { 19, 22, 26, 29, 33, 35, 38, 42, 44, 55, 66 })
            {
                int w = (10 * h + 22) / 44;
                var target = new Rectangle(31, 13, w, h);
                using (var g = Graphics.FromImage(frame))
                {
                    g.Clear(Color.FromArgb(44, 70, 83));
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(mark, target, new Rectangle(0, 0, 10, 44), GraphicsUnit.Pixel);
                }
                if (h < 26)
                {
                    foreach (int t in new[] {80, 90, 95, 100})
                        if (detector.TryFind(frame,t,out hit))
                            throw new Exception("Accepted undersized glyph at height " + h);
                    continue;
                }
                if (!detector.TryFind(frame, 95, out hit) ||
                    Math.Abs(hit.X + hit.Width/2 - target.X - w/2) > 2 ||
                    Math.Abs(hit.Y + hit.Height/2 - target.Y - h/2) > 2)
                    throw new Exception("Complete gold mark missed or misplaced at height " + h);
            }

            string[] controls = { "center only", "row gap", "split stem", "blue flash", "white flash",
                                  "missing neck", "missing cap", "missing dot", "striped glow" };
            foreach (string name in controls)
            {
                using (var g = Graphics.FromImage(frame))
                using (var gold = new SolidBrush(Color.FromArgb(255, 242, 158)))
                using (var orange = new SolidBrush(Color.FromArgb(248, 172, 98)))
                {
                    g.Clear(Color.FromArgb(44, 70, 83));
                    g.TranslateTransform(45, 33);
                    g.DrawImageUnscaled(mark, 0, 0);
                    switch (name)
                    {
                        case "center only":
                            g.FillRectangle(Brushes.Black,0,0,2,44);
                            g.FillRectangle(Brushes.Black,8,0,2,44);
                            break;
                        case "row gap": g.FillRectangle(Brushes.Black, 0, 16, 10, 1); break;
                        case "split stem": g.FillRectangle(Brushes.Black, 4, 12, 1, 18); break;
                        case "blue flash": g.FillRectangle(Brushes.Cyan, 3, 12, 4, 6); break;
                        case "white flash": g.FillRectangle(Brushes.White, 2, 15, 6, 6); break;
                        case "missing neck": g.FillRectangle(gold, 3, 29, 4, 7); break;
                        case "missing cap": g.FillRectangle(gold, 0, 0, 10, 9); break;
                        case "missing dot": g.FillRectangle(Brushes.Black, 0, 36, 10, 8); break;
                        case "striped glow":
                            g.FillRectangle(gold, 1, 0, 8, 44);
                            g.FillRectangle(orange, 1, 3, 8, 4);
                            g.FillRectangle(orange, 1, 30, 2, 3);
                            g.FillRectangle(orange, 1, 33, 8, 2);
                            g.FillRectangle(orange, 1, 37, 8, 3);
                            break;
                    }
                }
                foreach (int threshold in new[] { 80, 90, 95 })
                    if (detector.TryFind(frame, threshold, out hit))
                        throw new Exception("False gold mark on " + name + " at " + threshold + "%");
            }
        }
    }
}
