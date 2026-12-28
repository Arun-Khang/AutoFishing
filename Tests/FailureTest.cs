using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Threading;

namespace PointKey
{
    // Real Engine, Schedule, detectors and Windows OCR. Every capture and
    // input event stays in this in-memory scene, including mouse movement.
    internal sealed class Target {}
    internal static class Desktop
    {
        [ThreadStatic] internal static FailureTest Scene;
        internal struct Input { public int Key; }
        internal static Input ScanCode(Target t, int vk) { return new Input {Key=vk}; }
        internal static bool Down(int key) { return Scene.Down(key); }
        internal static Rectangle Bounds(Target t) { return Scene.Bounds; }
        internal static bool IsActive(Target t) { return true; }
        internal static Point CursorPosition() { return Scene.Cursor; }
        internal static bool At(Point p) { return Scene.Cursor == p; }
        internal static bool BelongsTo(Target t, Point p) { return Scene.Bounds.Contains(p); }
        internal static string PointProblem(Target t, Point p) { return BelongsTo(t,p) ? null : "Outside client"; }
        internal static string MoveProblem(Point p) { Scene.Cursor=p; return null; }
        internal static void Capture(Rectangle area, Bitmap frame) { Scene.Draw(area,frame); }
        internal static void Send(Input input, bool up) { Scene.Key(input.Key,up); }
        internal static void MouseButton(bool up) { throw new Exception("Unexpected mouse click"); }
    }

    internal sealed class FailureTest
    {
        private enum Case { Sticky, Repeated, Cooldown, Upgrade, Success, Preexisting, NoKorean, Stop, Duration,
                            SecondFailure, LastFailure, MissionThenBite, DoubleMission,
                            BiteThenMission, StickyAfterBite, SilentCast }
        private const string Mission = "길드 미션 달성";
        private readonly Case scenario;
        public readonly Rectangle Bounds = new Rectangle(-1410,57,1280,720);
        private readonly Point[] locations = {new Point(208,151),new Point(982,235),new Point(510,583)};
        // These cast points deliberately exclude the centered failure notice.
        private Point Signal
        {
            get { if (GameWindow) return new Point(1595,604);
                Point cast=presses[presses.Count-1]; return new Point(cast.X-5,cast.Y-90); }
        }
        private Point Center { get { return new Point(Bounds.Width/2,Bounds.Height/2); } }
        private readonly List<Point> presses = new List<Point>();
        private readonly List<long> released = new List<long>();
        private readonly long[] sampled = {-1,-1};
        private readonly long[] detected = {-1,-1};
        private readonly List<long> delays = new List<long>();
        private readonly int expectedFailures;
        private Engine run;
        private Bitmap mark;
        private Font font;
        private Exception failure;
        private int held, markFrames;
        private long firstMark = -1;
        private long missionGap = -1;
        private bool noticeBeforeCast, noticeAfterCast, noticeAfterRetry, localized;
        public Point Cursor;

        private FailureTest(Case scenario)
        {
            this.scenario = scenario;
            if (GameWindow)
            {
                Bounds = new Rectangle(963,37,3200,1400);
                locations = new[]{ new Point(1418,376), new Point(1279,451), new Point(1514,338) };
            }
            expectedFailures = scenario == Case.Repeated ? 2 :
                scenario == Case.Sticky || scenario == Case.Stop || scenario == Case.Duration ||
                scenario == Case.Cooldown || AfterSuccess ? 1 : 0;
        }

        private static void Check(bool ok,string message) { if (!ok) throw new Exception(message); }
        private Point Local(Point p) { return new Point(p.X-Bounds.X,p.Y-Bounds.Y); }
        private bool Interrupted { get { return scenario==Case.Stop || scenario==Case.Duration; } }
        private bool AfterSuccess { get { return scenario==Case.SecondFailure || scenario==Case.LastFailure; } }
        private bool AfterBite { get { return scenario==Case.BiteThenMission || scenario==Case.StickyAfterBite; } }
        private bool MissionCase { get { return AfterBite || scenario==Case.MissionThenBite || scenario==Case.DoubleMission; } }
        private bool GameWindow { get { return AfterSuccess || MissionCase; } }
        // In both cases the first two inputs succeed. The second cast either
        // times out before the bite, or fails just after a provisional catch.
        private int FailedInputCount { get { return scenario==Case.LastFailure ? 4 : 3; } }
        private int NoticeDelay { get { return scenario==Case.SecondFailure ? 2400 : 1200; } }

        // Each failure becomes visible 1200 ms after key-up. The first red
        // message can persist through a recast without becoming a new event.
        private string Notice(long now, out int index)
        {
            index = -1;
            if (scenario==Case.SilentCast)
            {
                // The first cast stays blank. Only the new cast receives a result.
                if (released.Count!=2 || now-released[1]<700) return null;
                index=0;
                return Mission;
            }
            if (AfterBite)
            {
                // A regular catch and a catch without a bite produce identical
                // notices. The first stays visible across the next cast.
                if (released.Count<2 || now-released[1]<450) return null;
                if (released.Count==2) return Mission;
                if (released.Count!=3) return null;
                long age=now-released[2];
                if (age<(scenario==Case.StickyAfterBite ? 3000 : 1360)) { index=0; return Mission; }
                if (scenario==Case.StickyAfterBite || missionGap<0 || now-missionGap<320) return null;
                if (now-missionGap>=1700) return null;
                index=1;
                return Mission;
            }
            if (scenario==Case.MissionThenBite)
            {
                // No first bite. The notice stays visible into the second cast.
                if (released.Count==0 || now-released[0]<550) return null;
                if (released.Count==1 || now-released[1]<1000) { index=0; return Mission; }
                // A fresh notice after an ordinary catch must not count again.
                return released.Count==3 && now-released[2]>=400 ? Mission : null;
            }
            if (scenario==Case.DoubleMission)
            {
                // Already present at startup. Only two subsequent notices count.
                if (released.Count==0 || now-released[0]<800) return Mission;
                int i=released.Count-1;
                long age=now-released[i];
                int onset=i==0 ? 1800 : 2200;
                if (age<onset || age>=onset+1150) return null;
                index=i;
                return Mission;
            }
            if (scenario==Case.Preexisting)
                return released.Count==0 || now-released[0]<2000 ? "실패" : null;
            if (released.Count==0) return null;
            if (AfterSuccess)
            {
                if (released.Count==2 && now-released[1]>=450 && now-released[1]<1500) return "성공";
                if (released.Count!=FailedInputCount) return null;
                long elapsed=now-released[FailedInputCount-1];
                if (elapsed<NoticeDelay || elapsed>=NoticeDelay+1150) return null;
                index=0;
                return scenario==Case.LastFailure ? "낚시 실패!" : "실패";
            }
            if (scenario==Case.Cooldown)
            {
                if (released.Count<2 || now-released[1]<1200 || now-released[1]>=3000) return null;
                index=0;
                return "실패";
            }
            if (expectedFailures==0)
            {
                if (now-released[0]<1200 || now-released[0]>=2450) return null;
                if (scenario==Case.Upgrade) return "강화 실패";
                return scenario==Case.Success ? "성공" : "실패";
            }
            for (int i=0; i<Math.Min(expectedFailures,released.Count); i++)
            {
                long age=now-released[i];
                if (age>=1200 && age<(scenario==Case.Sticky ? 6200 : 3000))
                {
                    index=i;
                    return i==1 ? "낚시 실패!" : "실패";
                }
            }
            return null;
        }

        private bool VisibleMark(long now)
        {
            if (scenario==Case.SilentCast) return false;
            if (AfterBite)
            {
                // The no-bite catch on cast two must lead to a normal third cast.
                int n=released.Count;
                if (n!=1 && n!=(scenario==Case.BiteThenMission ? 4 : 3)) return false;
                long age=now-released[n-1];
                int onset=n==3 ? 3400 : 2200;
                return age>=onset && age<onset+1000;
            }
            // Only the second cast has a mark. In DoubleMission, a simultaneous
            // completion notice must take priority over this reaction cue.
            if (MissionCase)
                return released.Count==2 && now-released[1]>=2200 && now-released[1]<3100;
            if (AfterSuccess)
            {
                int n=released.Count;
                if (n!=1 && !(scenario==Case.LastFailure && n==3) && n!=FailedInputCount+1) return false;
                long age=now-released[n-1];
                return age>=2200 && age<3100;
            }
            if (scenario==Case.Cooldown)
            {
                if (released.Count!=1 && released.Count!=3) return false;
                long age=now-released[released.Count-1];
                return age>=1150 && age<1750;
            }
            if (Interrupted || released.Count!=expectedFailures+1) return false;
            long start=released[expectedFailures]+(expectedFailures==0 ? 2600 : 1150);
            if (scenario==Case.Sticky) start=Math.Max(start,released[0]+6350);
            return now>=start && now-start<600;
        }

        public void Draw(Rectangle area, Bitmap frame)
        {
            Check(Bounds.Contains(area) && area.Size==frame.Size,"invalid capture "+area);
            var local=new Rectangle(Local(area.Location),area.Size);
            long now=run.Elapsed;
            int index;
            string text=Notice(now,out index);
            // Anchor the brief clear interval to an actual OCR capture so the
            // test exercises the same gap regardless of the initial poll phase.
            if (AfterBite && released.Count==3 && area==Bounds && text==null && missionGap<0) missionGap=now;
            // Without OCR only cast-local captures occur. Even a visible
            // failure message there must not be mistaken for a bite.
            Point notice=scenario==Case.NoKorean && presses.Count>0 ? presses[0] : Center;
            using (var g=Graphics.FromImage(frame))
            {
                g.Clear(scenario==Case.SecondFailure ? Color.FromArgb(158,105,58) :
                    scenario==Case.LastFailure ? Color.FromArgb(155,182,202) : Color.FromArgb(33,27,34));
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                if (text!=null && local.Contains(notice))
                {
                    if (released.Count==0) noticeBeforeCast=true;
                    else noticeAfterCast=true;
                    if (index>=0 && sampled[index]<0) sampled[index]=now;
                    if (index==0 && released.Count>1) noticeAfterRetry=true;
                    Brush ink=AfterBite || scenario==Case.SilentCast || scenario==Case.MissionThenBite ? Brushes.Gold :
                        scenario==Case.DoubleMission || scenario==Case.Repeated || scenario==Case.LastFailure ? Brushes.White :
                        scenario==Case.SecondFailure ? Brushes.OrangeRed : Brushes.Red;
                    SizeF size=g.MeasureString(text,font,400,StringFormat.GenericTypographic);
                    var at=new PointF(notice.X-local.X-size.Width/2,notice.Y-local.Y-size.Height/2);
                    if (GameWindow)
                        for(int x=-1;x<=1;x++) for(int y=-1;y<=1;y++)
                            g.DrawString(text,font,Brushes.Black,at.X+x,at.Y+y,StringFormat.GenericTypographic);
                    g.DrawString(text,font,ink,at,StringFormat.GenericTypographic);
                }
                if (VisibleMark(now) && local.IntersectsWith(new Rectangle(Signal,mark.Size)))
                {
                    g.DrawImageUnscaled(mark,Signal.X-local.X,Signal.Y-local.Y);
                    if (firstMark<0) firstMark=now;
                    if (local.Width<=60 && local.Height<=120) localized=true;
                    ++markFrames;
                }
            }
        }

        public bool Down(int key)
        {
            int n=MissionCase ? run.Cycles : run.Failures;
            if (n>0 && n<=detected.Length && detected[n-1]<0) detected[n-1]=run.Elapsed;
            return key==held || (key==0x77 && scenario==Case.Stop && run.Elapsed>=2850);
        }

        public void Key(int key,bool up)
        {
            long now=run.Elapsed;
            Check(key=='A' && (up ? held==key : held==0),"unbalanced or wrong key");
            Point p=Local(Cursor);
            Check(Array.IndexOf(locations,p)>=0,"input outside the chosen points");
            if (up)
            {
                Check(presses[presses.Count-1]==p,"cursor changed while key held");
                held=0;
                released.Add(now);
                firstMark=-1;
                markFrames=0;
                localized=false;
                return;
            }

            int n=presses.Count;
            if (scenario==Case.SilentCast)
            {
                if (n>0)
                {
                    Check(n==1 && run.Cycles==0 && run.Failures==0 && p!=presses[0],
                        "silent cast credited or repeated instead of a single fresh cast");
                    long delay=now-released[0];
                    Check(delay>=20000 && delay<21400,"incorrect silent cast delay: "+delay);
                    delays.Add(delay);
                }
            }
            else if (AfterBite)
            {
                if (n==2)
                    Check(run.Cycles==1 && p!=presses[1] && now-released[1]>=7000,
                        "ordinary result duplicated or second cast too early");
                else if (n==3 && scenario==Case.BiteThenMission)
                {
                    Check(run.Cycles==2 && p!=presses[2] && missionGap>=0 && sampled[1]>=missionGap+320 &&
                        detected[1]>=sampled[1],"stale mission counted or response sent without a bite");
                    long delay=now-detected[1];
                    Check(delay>=6990 && delay<8200,"wrong delay after fresh mission: "+delay);
                    delays.Add(delay);
                }
                else if (n>0)
                    Check(p==presses[n-1] && firstMark>=released[n-1]+2200 && markFrames>=2 &&
                        localized && VisibleMark(now),"reaction without fresh bite after ordinary catch");
            }
            else if (MissionCase)
            {
                if (n==1)
                {
                    Check(run.Cycles==1 && run.Failures==0 && p!=presses[0],"mission did not lead to a new cast");
                    Check(sampled[0]>=0 && detected[0]>=sampled[0],"stale mission counted before fresh notice");
                    long delay=now-detected[0];
                    Check(delay>=6990 && delay<8200,"bad mission cooldown: "+delay);
                    delays.Add(delay);
                }
                else if (n>1)
                    Check(scenario==Case.MissionThenBite && n==2 && p==presses[1] && run.Cycles==1 &&
                        firstMark>=released[1]+2200 && markFrames>=2 && localized && VisibleMark(now),
                        "extra key after mission or response without a confirmed second bite");
            }
            else if (AfterSuccess && n==2)
            {
                Check(run.Cycles==1 && run.Failures==0,"first catch not retained before second cast");
                Check(p!=presses[1] && now-released[1]>=7000,"second cast at old point or before cooldown");
            }
            else if (AfterSuccess ? n==FailedInputCount : scenario==Case.Cooldown ? n==2 : n>0 && n<=expectedFailures)
            {
                Check(!Interrupted,"retried after stop or deadline");
                Check(p!=presses[n-1],"reaction or repeated point instead of a fresh cast");
                int which=AfterSuccess || scenario==Case.Cooldown ? 0 : n-1;
                Check(sampled[which]>=released[n-1]+NoticeDelay && detected[which]>=sampled[which],"recast before detection");
                Check(run.Cycles==(AfterSuccess ? 1 : 0),"wrong number of completed cycles after failure");
                long delay=now-detected[which];
                Check(delay>=2990 && delay<4200,"bad recast delay from detection: "+delay);
                delays.Add(delay);
            }
            else if (n>0)
            {
                bool next=AfterSuccess ? n==1 || (scenario==Case.LastFailure && n==3) || n==FailedInputCount+1 :
                    scenario==Case.Cooldown ? n==1 || n==3 : n==expectedFailures+1;
                Check(next && p==presses[n-1],"extra cast or reaction at a different point");
                Check(firstMark>=released[n-1]+1100 && markFrames>=2 && localized && VisibleMark(now),
                    "reaction without fresh mark and local confirmation");
            }
            held=key;
            presses.Add(p);
        }

        private void Execute()
        {
            Desktop.Scene=this;
            try
            {
                using (mark=Samples.Mark())
                using (font=new Font("Malgun Gothic",31,FontStyle.Bold,GraphicsUnit.Pixel))
                {
                    bool silent=scenario==Case.SilentCast;
                    long duration=AfterSuccess || AfterBite || silent ? 29000 : MissionCase ? 19000 : scenario==Case.Duration ? 3400 : scenario==Case.Cooldown ? 9500 : 15500;
                    int limit=scenario==Case.BiteThenMission ? 3 : GameWindow || scenario==Case.Cooldown ? 2 : 1;
                    bool game=GameWindow || silent;
                    run=new Engine(new Target(),Bounds.Size,locations,'A',limit,duration,new Exclamation(mark),game ? 95 : 90,
                        koreanAvailable:scenario!=Case.NoKorean,castGuardMs:game ? 2000 : 800,centerSignal:game);
                    run.Run();
                    Check(held==0 && presses.Count==released.Count && run.Total==presses.Count,"unbalanced input count");
                    Check(noticeAfterCast,"notice never reached a capture");
                    Check(run.Failures==expectedFailures && run.Refills==0,"wrong failure or recovery count");
                    Check(run.Cancelled==(scenario==Case.Stop),"unexpected cancellation state");
                    if (silent)
                    {
                        Check(run.Total==2 && run.Cycles==1 && sampled[0]>=released[1]+700 && run.Elapsed<duration,
                            "silent recovery failed to finish on the next mission");
                        Check(Array.FindAll(run.History,line=>line.Contains("20초 동안 결과 미확인 후 다시 던지기")).Length==1 &&
                            Array.FindAll(run.History,line=>line.Contains(Mission+" 감지")).Length==1,
                            "missing silent cast recovery or mission history");
                    }
                    else if (AfterBite)
                    {
                        bool fresh=scenario==Case.BiteThenMission;
                        int counted=Array.FindAll(run.History,line=>line.Contains(Mission+" 감지")).Length;
                        Check(sampled[0]>=released[2] && missionGap>sampled[0],"old mission did not span recast");
                        Check(run.Cycles==limit && run.Total==(fresh ? 5 : 4) && counted==(fresh ? 1 : 0) &&
                            run.Elapsed<duration,"ordinary result blocked next catch or counted twice");
                    }
                    else if (MissionCase)
                    {
                        bool twice=scenario==Case.DoubleMission;
                        int counted=Array.FindAll(run.History,line=>line.Contains(Mission+" 감지")).Length;
                        Check(run.Cycles==2 && run.Total==(twice ? 2 : 3) && counted==(twice ? 2 : 1),
                            "wrong catch, mission or key count");
                        Check(run.Elapsed<duration,"mission flow stopped only by timeout");
                        if (twice)
                            Check(noticeBeforeCast && sampled[1]>=released[1]+2200 && run.Elapsed-sampled[1]<2000,
                                "missed second notice or waited for another cast after the limit");
                        else Check(noticeAfterRetry,"first mission did not persist through recast");
                    }
                    else if (Interrupted)
                    {
                        Check(run.Total==1 && run.Cycles==0 && sampled[0]>=0,"missed failure or stray cycle on interruption");
                        if (scenario==Case.Duration) Check(run.Elapsed>=duration,"deadline not reached");
                        Check(run.Elapsed<4100,"wait did not honor cancellation or duration");
                    }
                    else
                    {
                        int keys=AfterSuccess ? FailedInputCount+2 : scenario==Case.Cooldown ? 4 : expectedFailures+2;
                        Check(run.Cycles==(AfterSuccess ? 2 : 1) && run.Total==keys,"wrong cycle or key count");
                        if (AfterSuccess)
                            Check(delays.Count==1 && run.Elapsed<duration,"did not finish after a single retry");
                        if (scenario==Case.Preexisting) Check(noticeBeforeCast,"missing pre-cast fixture");
                        if (scenario==Case.Sticky) Check(noticeAfterRetry,"sticky notice not sampled after recast");
                    }
                    Console.WriteLine("PASS {0}  {1} ms  keys={2} cycles={3} failures={4} {5} delays=[{6}] ms",
                        scenario,run.Elapsed,run.Total,run.Cycles,run.Failures,silent ? "silent" : MissionCase ? "mission" : "retry",string.Join(", ",delays));
                }
            }
            catch (Exception ex)
            {
                failure=ex;
                Console.WriteLine("FAIL {0}  {1}\n{2}",scenario,ex,run==null ? "" : string.Join("\n",run.History));
            }
        }

        // The two-character white message must still be read when several
        // brightly colored labels compete for the OCR budget.
        private static void TestNotices()
        {
            var reader = new OutcomeReader();
            using (var frame = new Bitmap(3200,1400,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            using (var hud = new Font("Malgun Gothic",20,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var font = new Font("Malgun Gothic",24,FontStyle.Bold,GraphicsUnit.Pixel))
            foreach (string text in new[]{"실패", "낚시 실패!", "강화 실패", "실패 기록", "낚시 성공", "아리: 실패!",
                Mission, "길드 미션 달성!", "길드미션달성", "길드 미션 달성률", "미션 달성", "길드 미션", "길드 미션 실패", "아리: 길드 미션 달성", "대성공"})
            {
                FishingOutcome expected = text==Mission || text=="길드 미션 달성!" || text=="길드미션달성"
                    ? FishingOutcome.GreatSuccess :
                    text=="실패" || text=="낚시 실패!" ? FishingOutcome.Failure : FishingOutcome.None;
                using (var g = Graphics.FromImage(frame))
                {
                    g.Clear(Color.FromArgb(157,183,205));
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    for (int i=0; i<10; ++i)
                        g.DrawString("전투",hud,Brushes.Orange,1190+190*(i%5),510+310*(i/5),StringFormat.GenericTypographic);
                    var size=g.MeasureString(text,font,400,StringFormat.GenericTypographic);
                    for (int dx=-1; dx<=1; ++dx) for (int dy=-1; dy<=1; ++dy)
                        g.DrawString(text,font,Brushes.Black,1600-size.Width/2+dx,700-size.Height/2+dy,StringFormat.GenericTypographic);
                    g.DrawString(text,font,Brushes.White,1600-size.Width/2,700-size.Height/2,StringFormat.GenericTypographic);
                }
                Rectangle hit=Rectangle.Empty;
                FishingOutcome found=FishingOutcome.None;
                for (int i=0; i<4 && found==FishingOutcome.None; ++i) found=reader.Find(frame,out hit);
                Check(found==expected && (found==FishingOutcome.None || hit.Contains(1600,700)),
                    "Incorrect notice decision: "+text+" -> "+found);
                if (text==Mission)
                    Check(new OutcomeReader(false).Find(frame,out hit)==FishingOutcome.None,
                        "mission detected outside game mode");
            }
            // A short mission notice should not have to wait behind large HUD
            // labels for multiple frames. Check the very first capture.
            using (var frame = new Bitmap(3200,1400,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            using (var larger = new Font("Malgun Gothic",32,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var smaller = new Font("Malgun Gothic",21,FontStyle.Bold,GraphicsUnit.Pixel))
            {
                using (var g = Graphics.FromImage(frame))
                {
                    g.Clear(Color.FromArgb(28,34,39));
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    var size=g.MeasureString(Mission,smaller,400,StringFormat.GenericTypographic);
                    g.DrawString(Mission,smaller,Brushes.White,1600-(int)size.Width/2,700-(int)size.Height/2,StringFormat.GenericTypographic);
                    for (int i=0; i<32; ++i)
                        g.DrawString(i%2==0 ? "전투" : "준비",larger,i%3==0 ? Brushes.Cyan : Brushes.Orange,
                            960+180*(i%8),265+180*(i/8),StringFormat.GenericTypographic);
                }
                Rectangle hit;
                Check(new OutcomeReader().Find(frame,out hit)==FishingOutcome.GreatSuccess &&
                    hit.Contains(1600,700), "HUD labels starved a centered mission");
            }
            Console.WriteLine("PASS OCR with bright background, competing labels and unrelated text");
        }

        [MTAThread]
        private static int Main(string[] args)
        {
            if (!KoreanOcr.Available) { Console.WriteLine("SKIP: Korean Windows OCR unavailable."); return 0; }
            if (args.Length==0)
            {
                try { TestNotices(); }
                catch (Exception ex) { Console.WriteLine("FAIL Notice OCR: "+ex); return 1; }
            }
            var tests=new List<FailureTest>();
            var workers=new List<Thread>();
            foreach (Case scenario in Enum.GetValues(typeof(Case)))
            {
                if (args.Length>0 && !scenario.ToString().Equals(args[0],StringComparison.OrdinalIgnoreCase)) continue;
                var test=new FailureTest(scenario);
                var thread=new Thread(test.Execute) { IsBackground=true };
                tests.Add(test);
                workers.Add(thread);
                thread.Start();
            }
            if (tests.Count==0) { Console.WriteLine("No such scenario"); return 2; }
            foreach (var thread in workers)
                if (!thread.Join(32000)) { Console.WriteLine("Worker timeout"); return 2; }
            return tests.Exists(t=>t.failure!=null) ? 1 : 0;
        }
    }
}
