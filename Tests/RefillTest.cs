using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Threading;

namespace PointKey
{
    // This executable never links the application's real desktop implementation.
    internal sealed class Target {}
    internal static class Desktop
    {
        [ThreadStatic] internal static RefillTest Scene;
        internal struct Input { public int Key; }
        internal static Input ScanCode(Target t, int vk) { return new Input { Key=vk }; }
        internal static bool Down(int key) { return Scene.Down(key); }
        internal static Rectangle Bounds(Target t) { return Scene.Bounds; }
        internal static bool IsActive(Target t) { return true; }
        internal static Point CursorPosition() { return Scene.Cursor; }
        internal static bool At(Point p) { return p == Scene.Cursor; }
        internal static string PointProblem(Target t, Point p) { return BelongsTo(t,p) ? null : "Outside client"; }
        internal static bool BelongsTo(Target t, Point p) { return Scene.Bounds.Contains(p); }
        internal static string MoveProblem(Point p) { Scene.Move(p); return null; }
        internal static void Capture(Rectangle area, Bitmap frame) { Scene.Draw(area,frame); }
        internal static void Send(Input input, bool up) { Scene.Key(input.Key,up); }
        internal static void MouseButton(bool up) { Scene.Button(up); }
    }

    internal sealed class RefillTest
    {
        private enum Case { Success, OtherGradeOnly, StopDrag, UnconfirmedUse, OtherNotice }
        private enum State { Ready, Notice, Idle, Maximum, Reset, Closed, Waiting, Done }
        private readonly Case scenario;
        private State state;
        public readonly Rectangle Bounds = new Rectangle(-1380,47,1200,700);
        private readonly Point[] locations = {new Point(75,160), new Point(990,302), new Point(472,583)};
        private readonly Rectangle row = new Rectangle(350,280,499,100);
        private readonly Point bar = new Point(150,623);
        private readonly List<Point> casts = new List<Point>();
        private Engine run;
        private Bitmap skill, mark, meter, item, full, active;
        private bool held;
        private int keyHeld, opens, steps, uses, escapes, resetFrames;
        private long closedAt, recastAt;
        private Exception failure;
        public Point Cursor;

        private RefillTest(Case scenario) { this.scenario=scenario; }
        private static void Check(bool ok,string reason) { if (!ok) throw new Exception(reason); }
        private static bool Near(Point p,int x,int y) { return Math.Abs(p.X-x)<=3 && Math.Abs(p.Y-y)<=3; }
        private Point Local(Point p) { return new Point(p.X-Bounds.X,p.Y-Bounds.Y); }
        private static Bitmap Image(int n)
        {
            using (var s=typeof(RefillTest).Assembly.GetManifestResourceStream("Recovery"+n+".png"))
            using (var b=new Bitmap(s)) return new Bitmap(b);
        }

        // Wrong-grade lookalikes have the same bottle, slider and active use button.
        private void WrongGrade(Graphics g,int y,string grade)
        {
            g.DrawImageUnscaled(item,row.Left,y);
            g.DrawImageUnscaled(active,row.Left+402,y+51);
            using (var ink=new SolidBrush(Color.FromArgb(10,172,228)))
            using (var bg=new SolidBrush(Color.FromArgb(25,25,28)))
            using (var font=new Font("Malgun Gothic",18,FontStyle.Bold,GraphicsUnit.Pixel))
            {
                g.FillRectangle(bg,row.Left+92,y+22,20,23);
                g.DrawString(grade,font,ink,new PointF(row.Left+93,y+20),StringFormat.GenericTypographic);
            }
        }

        public void Draw(Rectangle area, Bitmap frame)
        {
            Check(Bounds.Contains(area) && frame.Size==area.Size,"wrong capture rectangle");
            using (Graphics g=Graphics.FromImage(frame))
            {
                g.Clear(Color.FromArgb(35,25,26));
                g.TranslateTransform(Bounds.X-area.X,Bounds.Y-area.Y);
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                g.DrawImageUnscaled(skill,970,612);
                g.DrawImageUnscaled(meter,bar);
                if (state==State.Notice || state==State.Closed || state==State.Waiting)
                {
                    // Keep the original notice through the recast to check suppression.
                    string text=scenario==Case.OtherNotice ? "생명의 기운이 충분합니다." : "생명의 기운이 부족합니다.";
                    using (var f=new Font("Malgun Gothic",22,FontStyle.Regular,GraphicsUnit.Pixel))
                        g.DrawString(text,f,Brushes.Red,new PointF(435,73),StringFormat.GenericTypographic);
                }
                if (state==State.Idle || state==State.Maximum || state==State.Reset)
                {
                    WrongGrade(g,row.Top-105,"하");
                    WrongGrade(g,row.Top+105,"상");
                    if (scenario!=Case.OtherGradeOnly) g.DrawImageUnscaled(item,row.Location);
                    if (state==State.Maximum)
                    {
                        g.DrawImageUnscaled(full,row.Left+101,row.Top+53);
                        g.DrawImageUnscaled(active,row.Left+402,row.Top+51);
                    }
                    if (state==State.Reset) ++resetFrames;
                }
                if (state==State.Waiting && run.Elapsed-recastAt>=1100)
                {
                    Point cast=Local(casts[1]);
                    g.DrawImageUnscaled(mark,cast.X-mark.Width/2,cast.Y-90);
                }
            }
        }

        public bool Down(int key)
        {
            return (key==1 && held) || key==keyHeld || (key==0x77 && scenario==Case.StopDrag && steps>=4);
        }

        public void Move(Point p)
        {
            Check(Bounds.Contains(p),"motion outside client");
            if (held)
            {
                Check(state==State.Idle && row.Contains(Local(p)),"drag escaped middle row");
                Check(p.X>Cursor.X && Math.Abs(p.Y-Cursor.Y)<=2,"invalid slider trajectory");
                ++steps;
            }
            Cursor=p;
        }

        public void Button(bool up)
        {
            Check(held==up && keyHeld==0,"unbalanced mouse action");
            held=!up;
            Point p=Local(Cursor);
            if (state==State.Notice)
            {
                Check(scenario!=Case.OtherNotice && Near(p,bar.X+173,bar.Y+9),"bad plus click");
                if (up) { ++opens; state=State.Idle; }
                return;
            }
            Check(row.Contains(p) && scenario!=Case.OtherGradeOnly,"clicked another grade");
            if (state==State.Idle)
            {
                if (!up) Check(Near(p,row.Left+135,row.Top+70),"missed slider");
                else if (scenario!=Case.StopDrag)
                {
                    Check(steps>3 && Near(p,row.Left+255,row.Top+70),"missed slider endpoint");
                    state=State.Maximum;
                }
                return;
            }
            Check(state==State.Maximum && Near(p,row.Left+449,row.Top+70) && uses==0,"invalid or repeated use");
            if (up)
            {
                ++uses;
                if (scenario!=Case.UnconfirmedUse) state=State.Reset;
            }
        }

        public void Key(int key,bool up)
        {
            Check((up ? keyHeld==key : keyHeld==0) && !held,"unbalanced key event");
            keyHeld=up ? 0 : key;
            if (key==0x1b)
            {
                Check(state==State.Reset && resetFrames>=2 && uses==1,"premature escape");
                if (up) { ++escapes; state=State.Closed; closedAt=run.Elapsed; }
                return;
            }
            Check(key=='A' && Array.IndexOf(locations,Local(Cursor))>=0,"wrong fishing key or point");
            if (!up) return;
            casts.Add(Cursor);
            switch (state)
            {
                case State.Ready: state=State.Notice; break;
                case State.Closed:
                    Check(run.Elapsed-closedAt>=950 && run.Refills==1,"early recast");
                    state=State.Waiting; recastAt=run.Elapsed; break;
                case State.Waiting:
                    Check(run.Elapsed-recastAt>=1100 && casts[1]==Cursor,"reaction without mark or at another point");
                    state=State.Done; break;
                default: throw new Exception("unexpected fishing key");
            }
        }

        private void Execute()
        {
            Desktop.Scene=this;
            try
            {
                using(skill=Samples.Skill())
                using(mark=Samples.Mark())
                using(meter=Image(1))
                using(item=Image(2))
                using(full=Image(3))
                using(active=Image(4))
                {
                    long timeout=scenario==Case.OtherNotice ? 2200 : 15000;
                    run=new Engine(new Target(),Bounds.Size,locations,'A',1,timeout,new Exclamation(mark),90,true,0x77,true,koreanAvailable:true,castGuardMs:800);
                    string error=null;
                    try { run.Run(); }
                    catch (InvalidOperationException ex) { error=ex.Message; }
                    Check(!held && keyHeld==0,"stuck mouse or key");
                    Check(run.Total==casts.Count,"escape counted as a cast");
                    Check(opens==(scenario==Case.OtherNotice ? 0 : 1),"wrong dialog count");
                    if (scenario==Case.Success)
                    {
                        Check(error==null && uses==1 && escapes==1 && state==State.Done &&
                              casts.Count==3 && run.Refills==1 && run.Cycles==1,"recovery not completed: "+error);
                        Check(Array.Exists(run.History, line=>line.Contains("보충 후 다시 던지기")) &&
                              Array.Exists(run.History, line=>line.Contains("2회 확인")),"missing key reasons");
                    }
                    else
                    {
                        Check(casts.Count==1 && run.Cycles==0 && run.Refills==0 && escapes==0,"unexpected resume");
                        Check(uses==(scenario==Case.UnconfirmedUse?1:0),"wrong use count");
                        if (scenario==Case.StopDrag)
                            Check(error==null && run.Cancelled && steps==4,"F8 failed to abort drag");
                        else if (scenario==Case.OtherGradeOnly)
                            Check(error!=null && error.Contains("중급") && steps==0,"lookalike not rejected");
                        else if (scenario==Case.UnconfirmedUse)
                            Check(error!=null && error.Contains("재사용"),"unexpected confirmation");
                        else Check(error==null && run.Elapsed>=timeout,"other notice triggered recovery");
                    }
                    Console.WriteLine("PASS {0}: {1}ms, opens={2}, drag steps={3}, uses={4}, Esc={5}, casts={6}, cycles={7}",
                        scenario,run.Elapsed,opens,steps,uses,escapes,casts.Count,run.Cycles);
                }
            }
            catch (Exception ex)
            {
                failure=ex;
                Console.WriteLine("FAIL {0} ({1}): {2}",scenario,state,ex);
            }
        }

        [MTAThread]
        private static int Main()
        {
            if (!KoreanOcr.Available)
            {
                Console.WriteLine("SKIP: Windows Korean OCR unavailable.");
                return 0;
            }
            var tests=new List<RefillTest>();
            var workers=new List<Thread>();
            foreach (Case scenario in Enum.GetValues(typeof(Case)))
            {
                var test=new RefillTest(scenario);
                var worker=new Thread(test.Execute) {IsBackground=true};
                tests.Add(test);
                workers.Add(worker);
                worker.Start();
            }
            foreach (var worker in workers)
                if (!worker.Join(24000)) { Console.WriteLine("FAIL: worker timeout"); return 2; }
            return tests.Exists(t=>t.failure!=null)?1:0;
        }
    }
}
