using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace PointKey
{
    internal sealed class Target {}

    // No real desktop is linked. The two captures replay caller-owned bitmaps.
    internal static class Desktop
    {
        internal static Bitmap First, Second;
        internal static int Captures;
        internal static bool Covered;
        internal static Rectangle Bounds(Target target)
        {
            return new Rectangle(-970,80,First.Width,First.Height);
        }

        internal static void Capture(Rectangle bounds, Bitmap frame)
        {
            if (frame.Size!=bounds.Size || Captures>=2) throw new Exception("Bad capture");
            using (Graphics g=Graphics.FromImage(frame))
                g.DrawImageUnscaled(++Captures==1 ? First : Second,Point.Empty);
        }

        internal static bool BelongsTo(Target target,Point p)
        {
            return Bounds(target).Contains(p) && !Covered;
        }
    }

    internal static class SkillCheckTest
    {
        static IconFinder finder;
        static int passed;
        static readonly Size client = new Size(780,460);

        static Bitmap Scene()
        {
            var frame = new Bitmap(client.Width,client.Height,PixelFormat.Format32bppRgb);
            using(var g=Graphics.FromImage(frame)) g.Clear(Color.FromArgb(24,32,44));
            return frame;
        }

        static void Draw(Bitmap frame, Bitmap art, Rectangle box, bool hideLabel)
        {
            using (var g=Graphics.FromImage(frame))
            using (var edges=new ImageAttributes())
            {
                edges.SetWrapMode(WrapMode.TileFlipXY);
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.Half;
                g.DrawImage(art,box,0,0,art.Width,art.Height,GraphicsUnit.Pixel,edges);
                if (hideLabel)
                    g.FillRectangle(Brushes.Black,box.Left,box.Top+box.Height*7/10,box.Width,box.Height/3);
            }
        }

        static void Locate(string label, Bitmap frame, Rectangle expected)
        {
            Rectangle hit;
            try { hit=SkillCheck.Locate(finder,frame); }
            catch(InvalidOperationException)
            {
                if (!expected.IsEmpty) throw new Exception(label+" did not match "+expected);
                ++passed;
                return;
            }
            if (expected.IsEmpty && hit.IsEmpty) { ++passed; return; }
            if (expected.IsEmpty || Math.Abs(hit.X-expected.X)>2 || Math.Abs(hit.Y-expected.Y)>2 ||
                Math.Abs(hit.Width-expected.Width)>3 || Math.Abs(hit.Height-expected.Height)>3)
                throw new Exception(label+" expected "+expected+" but found "+hit);
            ++passed;
        }

        static void Pair(string name, Bitmap first, Bitmap second, bool covered, bool expected)
        {
            Desktop.First=first;
            Desktop.Second=second;
            Desktop.Captures=0;
            Desktop.Covered=covered;
            bool accepted=true;
            using (var frame=Scene())
            {
                try { accepted=SkillCheck.TryVerifyTwice(new Target(),frame,delegate { return false; }); }
                catch (InvalidOperationException) { accepted=false; }
            }
            if (accepted!=expected || (accepted && Desktop.Captures!=2)) throw new Exception(name+" unexpected verification");
            ++passed;
        }

        static void Scales(Bitmap art, int[] widths)
        {
            foreach(int width in widths)
            foreach(bool blank in new[]{false,true})
            using(var frame=Scene())
            {
                var box=new Rectangle(135+width,42+width%19,width,(int)Math.Round(width*art.Height/(double)art.Width));
                Draw(frame,art,box,blank);
                Locate(blank ? "blank lower band" : "unaltered icon",frame,box);
            }
        }

        static void Check(bool quick)
        {
            using (var wide=Samples.Skill())
            using (var square=Samples.SkillSquare())
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Recovery1.png"))
            using (var meter=new Bitmap(stream))
            using (var first=Scene())
            using (var second=Scene())
            using (var empty=Scene())
            {
                finder=new IconFinder(wide);
                Scales(wide,quick ? new[]{55} : new[]{42,48,51,55,61,68,76,82});
                Scales(square,quick ? new[]{82} : new[]{36,42,48,55,64,72,82,90,100,112,124});
                Locate("blank",empty,Rectangle.Empty);
                var slot=new Rectangle(284,353,82,82);
                Draw(first,square,slot,false);
                Draw(second,square,slot,true);
                Pair("stable artwork, changing shortcut",first,second,false,true);
                Pair("covered icon",first,second,true,false);
                Pair("disappearing icon",first,empty,false,false);
                using(var moved=Scene())
                {
                    Draw(moved,square,new Rectangle(slot.X+11,slot.Y,82,82),false);
                    Pair("changed position",first,moved,false,false);
                }
                Draw(first,wide,new Rectangle(160,102,55,49),false);
                Locate("duplicate without meter",first,Rectangle.Empty);
                using(var g=Graphics.FromImage(first)) g.DrawImageUnscaled(meter,305,300);
                Locate("only one icon near meter",first,slot);
                Draw(first,square,new Rectangle(580,351,82,82),true);
                Locate("two icons near meter",first,Rectangle.Empty);
            }
        }

        static int Main(string[] args)
        {
            try
            {
                Check(args.Length>0 && args[0]=="quick");
                Console.WriteLine("PASS skill icon detection and stable placement ({0} cases)",passed);
                return 0;
            }
            catch(Exception ex)
            {
                Console.WriteLine("FAIL skill icon tests: "+ex.Message);
                return 1;
            }
        }
    }
}
