using System;
using System.Drawing;
using System.Drawing.Imaging;
using PointKey;

// In-memory regression scenes. Background color, reflection, blending and
// subpixel sampling vary independently of the detector's alignment.
internal static class WaterScenes
{
    const int W=560,H=742;
    static string[] names={"deep","turquoise","sunlit","amber"};
    static int[,] colors={{25,37,65},{26,139,158},{153,183,203},{155,104,61}};
    static int[] sizes={26,29,31,33,35,38,40,42,44,48,50,53,60,66};
    static int Clip(double x){return Math.Max(0,Math.Min(255,(int)Math.Round(x)));}
    static int RGB(int r,int g,int b){return (255<<24)|(r<<16)|(g<<8)|b;}
    static unsafe Bitmap Pond(int k)
    {
        var b=new Bitmap(W,H,PixelFormat.Format32bppRgb);
        var bits=b.LockBits(new Rectangle(0,0,W,H),ImageLockMode.WriteOnly,b.PixelFormat);
        var rand=new Random(1234+k);
        try
        {
            for(int y=0;y<H;y++)
            {
                int* row=(int*)((byte*)bits.Scan0+bits.Stride*y);
                for(int x=0;x<W;x++)
                {
                    double ripple=Math.Sin(y*.14+k+Math.Sin(x*.062))+Math.Cos(y*.37+x*.03+Math.Sin(x*.11+y*.07));
                    double z=12*ripple+9*Math.Sin(x*.015+y*.008)+8*rand.NextDouble();
                    if (ripple>1.8) z+=230*(ripple-1.8);
                    row[x]=RGB(Clip(colors[k,0]+z),Clip(colors[k,1]+z),Clip(colors[k,2]+z*.82));
                }
            }
        } finally { b.UnlockBits(bits); }
        return b;
    }
    // Independent bilinear subpixel rasterizer for foreground-only test scenes.
    static void Render(Bitmap frame, Bitmap mark, Rectangle box, int variation, int k)
    {
        double sx=variation==1||variation==3 ? .21+.155*k:0;
        double sy=variation==1||variation==3 ? .78-.18*k:0;
        bool tint=variation==2||variation==3;
        double alpha=variation==3?.84:1;
        int x0=box.X,y0=box.Y;
        for(int j=-1;j<=box.Height+1;j++) for(int i=-1;i<=box.Width+1;i++)
        {
            double u=(i+.5-sx)*mark.Width/box.Width-.5,v=(j+.5-sy)*mark.Height/box.Height-.5;
            int xx=(int)Math.Floor(u),yy=(int)Math.Floor(v);
            double r=0,g=0,b=0,a=0;
            for(int y=yy;y<=yy+1;y++) for(int x=xx;x<=xx+1;x++)
            {
                if(x<0||x>=mark.Width||y<0||y>=mark.Height) continue;
                var c=mark.GetPixel(x,y);
                double w=(1-Math.Abs(u-x))*(1-Math.Abs(v-y))*alpha*c.A/255;
                a+=w; r+=w*c.R;g+=w*c.G;b+=w*c.B;
            }
            if(a==0)continue;
            var bg=frame.GetPixel(x0+i,y0+j);
            if(tint)
            {
                double contrast=k%2==0?.86:1.045;
                r=(r-128*a)*contrast+(128+(k-2)*3)*a;
                g=(g-128*a)*contrast+(128+(k==1?7:-5))*a;
                b=(b-128*a)*contrast+(128+(k==2?10:-4))*a;
            }
            frame.SetPixel(x0+i,y0+j,Color.FromArgb(Clip(r+bg.R*(1-a)),Clip(g+bg.G*(1-a)),Clip(b+bg.B*(1-a))));
        }
    }
    static void Decoys(Bitmap bg,int seed,int kind)
    {
        if(kind==0)return;
        var rnd=new Random(seed);
        Color[] palette={Color.White,Color.LightBlue,Color.Cyan,Color.Orange,Color.Goldenrod,Color.FromArgb(255,232,141)};
        using(var g=Graphics.FromImage(bg))
        {
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            for(int i=0;i<24;i++)
            {
                int x=rnd.Next(15,W-18),y=rnd.Next(10,H-78),h=rnd.Next(26,68),w=Math.Max(6,h/4);
                var c=palette[(i+kind)%palette.Length];
                using(var pen=new Pen(Color.FromArgb(210,c),rnd.Next(1,5)))
                using(var brush=new SolidBrush(c))
                {
                    if(kind==1)g.DrawLine(pen,x,y,x+rnd.Next(-6,6),y+h);
                    else if(kind==2)
                    {
                        g.FillPolygon(brush,new Point[]{new Point(x,y),new Point(x+w,y),new Point(x+w*2/3,y+h*2/3),new Point(x+w/3,y+h*2/3)});
                        g.FillEllipse(brush,x,y+h-w,w,w);
                    }
                    else if(kind==3)
                    {
                        g.DrawEllipse(pen,x,y,w+14,w/2+2);
                        g.DrawLine(pen,x+6,y+4,x+7,y+h/2);
                    }
                    else if(kind==4)
                    {
                        g.FillRectangle(brush,x,y,w,h);
                        g.FillRectangle(Brushes.DarkOrange,x,y+h/12,w,h/8);
                        g.FillRectangle(Brushes.DarkOrange,x,y+3*h/4,w,h/7);
                    }
                    else if(kind==5)
                    {
                        g.DrawLine(pen,x-w,y,x+w,y);
                        g.DrawLine(pen,x,y-h/5,x,y+h/5);
                        g.FillEllipse(brush,x-3,y-3,7,7);
                    }
                }
            }
        }
    }

    internal static void Verify(Bitmap mark, Exclamation detector)
    {
        var rng = new Random(928441);
        int found=0, rejected=0;
        Rectangle hit;
        for (int k=0; k<names.Length; k++)
        using (var pond=Pond(k))
        {
            for (int kind=0; kind<6; kind++)
            for (int i=0; i<4; i++)
            using (var frame=(Bitmap)pond.Clone())
            {
                Decoys(frame,rng.Next(),kind);
                if (detector.TryFind(frame,95,out hit))
                    throw new Exception("Water false positive "+names[k]+" distraction "+kind+" at "+hit);
                ++rejected;
            }
            for (int mode=0; mode<4; mode++)
            foreach (int height in sizes)
            using (var frame=(Bitmap)pond.Clone())
            {
                var box=new Rectangle(rng.Next(5,W-35),rng.Next(5,H-80),(height*10+22)/44,height);
                Render(frame,mark,box,mode,k);
                if (!detector.TryFind(frame,95,out hit) ||
                    Math.Abs(hit.X+hit.Width*.5-box.X-box.Width*.5)>3 ||
                    Math.Abs(hit.Y+hit.Height*.5-box.Y-box.Height*.5)>4)
                    throw new Exception("Water miss "+names[k]+" variant "+mode+" expected "+box+" found "+hit);
                ++found;
            }
        }
        Console.WriteLine("PASS water: {0} scaled signals, {1} negatives at 95%",found,rejected);
    }
}
