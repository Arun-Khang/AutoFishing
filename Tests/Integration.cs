using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using PointKey;

internal sealed class Scenario
{
    internal string Mode;
    internal Engine Runner;
    internal Rectangle Bounds = new Rectangle(-900,219,720,400);
    bool CenterSignal { get { return Mode=="scoped" || Mode=="cast-lock" || Mode=="double-center"; } }
    // Screen pixels. The camera moves the float to the middle of the game
    // client independently of which registered point received the key.
    internal Rectangle Hit
    {
        get
        {
            if (Events.Count==0) return Rectangle.Empty;
            if (CenterSignal) return new Rectangle(Bounds.X+1595,Bounds.Y+604,10,44);
            Point cast=Events[(Events.Count-1)/4*4].Cursor;
            return new Rectangle(cast.X-5,Math.Max(Bounds.Top+10,cast.Y-85),10,44);
        }
    }
    internal Point Cursor;
    internal bool Pressed;
    internal List<KeyEvent> Events = new List<KeyEvent>();
    internal List<long> Movements = new List<long>();
    internal HashSet<Point> Probes = new HashSet<Point>();
    internal Point FirstProbe;
    internal int Refusals;
    internal long BlockedAt=-1;
    internal long ToggleUp=-1;
    long toggleDown=-1, retryDelay=-1;
    bool missing, interrupted, conflict, droppedRecheck;
    internal Exception Failure;
    internal static string Original;
    Bitmap trigger,icon;
    int captures, visibleFrames, fullHits, localHits, iconFrames, castDecoys, otherFrames;
    long firstHit, lastHit;
    Point[] points;
    int pointCount, limit, duration, key;
    internal Scenario(string mode, int n, int cap, int ms, int vk)
    {
        Mode=mode; pointCount=n; limit=cap; duration=ms; key=vk;
        if(CenterSignal) Bounds=new Rectangle(-3300,64,3200,1400);
        missing=mode=="missing-icon" || mode=="square-missing";
        interrupted=mode=="stop-icon" || mode=="timed-icon" || mode=="focus-icon";
        conflict=mode=="b-stop-conflict" || mode=="held-b";
    }

    bool NeedsToggle { get { return missing || interrupted || Mode=="square-restored"; } }

    internal void RecordToggle(bool up)
    {
        Assert(NeedsToggle && iconFrames==1 && Events.Count==0 && Cursor.IsEmpty,"unexpected B input");
        Assert((toggleDown>=0)==up && ToggleUp<0,"B was repeated or released out of order");
        if (up) ToggleUp=Runner.Elapsed;
        else toggleDown=Runner.Elapsed;
    }

    internal void BeforeKeyDown()
    {
        if (Events.Count%4==0)
        {
            fullHits=localHits=0;
            return;
        }
        Assert(fullHits>=1 && localHits>=1 && lastHit-firstHit>=55,"missing second local capture");
        Assert(Runner.Elapsed-firstHit<1500,"late reaction");
        Assert(Runner.Elapsed-Events[Events.Count-1].Time>=1100,"reaction during early exclusion");
    }

    bool Visible(long age,bool moved)
    {
        bool waiting=Events.Count%4==2;
        bool fresh=waiting && age>=1100;
        switch(Mode)
        {
            case "scoped": return waiting && age>=4600 && age<4850;
            case "cast-lock": return waiting && age>=3100;
            case "double-center": return waiting && age>=2200;
            case "guard-mark": return waiting && age>=1900 && age<3200;
            case "guard-old": return waiting && age>=1050;
            case "guard-gone": return waiting && age>=1750 && age<1970;
            case "recover-recheck": case "drift-four": return waiting && age>=2200 && age<3100;
            case "already-visible": return true;
            case "early-flash": return waiting && age>=350 && age<740;
            case "early-stays": return waiting && age>=400;
            case "short-clear": return age<950 || age>=1110;
            case "short-bite": return fresh && age<1230;
            case "two-frames-flash": return fresh && age<1145;
            case "one-frame": return fresh && visibleFrames==0;
            case "vanished-on-aim": return fresh && !moved;
            case "persistent": return fresh || Events.Count>=4;
            case "flicker": return fresh || Events.Count==4 || (Events.Count==6 && (age<175 || age>=290));
            case "region-in": case "region-out": case "count": case "manual": case "partial": case "covered-on-aim": case "jumping":
            case "cover-trigger": case "stop-cooldown": case "timed-cooldown":
            case "blocked-response": case "square-bound": case "square-no-label": case "square-restored": return fresh;
            default: return false;
        }
    }

    internal void Draw(Rectangle r, Bitmap frame)
    {
        Assert(Bounds.Contains(r) && frame.Size==r.Size,"capture outside target");
        bool client=r==Bounds;
        bool local=false;
        if (client)
        {
            if (Events.Count==0)
            {
                ++iconFrames;
                if (NeedsToggle && iconFrames==2)
                {
                    Assert(ToggleUp>=0,"rescanned before releasing B");
                    retryDelay=Runner.Elapsed-ToggleUp;
                    Assert(retryDelay>=3000 && retryDelay<3500,"wrong B release to retry delay "+retryDelay);
                }
            }
            else Assert(Mode=="scoped","unexpected full frame for signal detection");
        }
        else
        {
            Assert(Events.Count>=2,"signal scan before the cast");
            Point cast=Events[(Events.Count-1)/4*4].Cursor;
            Point anchor=CenterSignal ? new Point(Bounds.Width/2,Bounds.Height/2) :
                new Point(cast.X-Bounds.X,cast.Y-Bounds.Y);
            Rectangle expected=Engine.FishingArea(Bounds.Size,anchor);
            expected.Offset(Bounds.Location);
            if (CenterSignal)
                Assert(Bounds.X<0 && expected==new Rectangle(Bounds.Left+1320,Bounds.Top+308,560,742),"wrong central area dimensions");
            Assert(expected.Contains(r),"capture left the expected search area");
            local=r!=expected;
            if (local) Assert(r.Width<=60 && r.Height<=120,"second capture was too large");
            if (CenterSignal) Assert(r.Contains(Hit),"central signal missing from primary or confirmation crop");
        }
        ++captures;
        long t=Runner.Elapsed;
        long age=Events.Count==0 ? -1 : t-Events[Events.Count-1].Time;
        bool moved=Movements.Count>(Events.Count+3)/4;
        bool visible=Visible(age,moved);
        if (Mode=="recover-recheck" && visible && local && !droppedRecheck)
        {
            // A single bad local capture must not permanently disarm a still-visible bite.
            visible=false;
            droppedRecheck=true;
        }
        if (visible && !client)
        {
            ++visibleFrames;
            if (local) { ++localHits; lastHit=t; }
            else if (++fullHits==1) firstHit=t;
        }
        using(var g=Graphics.FromImage(frame))
        {
            g.Clear(Color.FromArgb(20,31,45));
            g.TranslateTransform(Bounds.Left-r.Left,Bounds.Top-r.Top);
            bool showIcon=NeedsToggle ? Mode=="square-restored" && ToggleUp>=0 :
                !conflict && Mode!="manual" && (Mode!="lost-icon" || iconFrames==1);
            if (showIcon)
                g.DrawImageUnscaled(icon,Mode=="moving-icon"&&captures==2?88:80,Mode.StartsWith("square-")?280:320);
            if (Mode=="duplicate") g.DrawImageUnscaled(icon,205,320);
            // Old point-relative scans would see these decoys, but they
            // are outside the central rectangle even after camera motion.
            if ((Mode=="cast-lock" || Mode=="scoped") && Events.Count==2 && age>=2250 && age<2700)
            {
                Point cast=Events[0].Cursor;
                DrawDecoy(g,new Point(cast.X-Bounds.X,cast.Y-Bounds.Y));
                if (!client) ++castDecoys;
            }
            if (Mode=="scoped" && Events.Count==2)
            {
                if (age>=3140 && age<3830)
                {
                    Point other=points.First(p=>p.X+Bounds.X!=Cursor.X);
                    DrawDecoy(g,other);
                    if (!client) ++otherFrames;
                }
                if (age>=2680 && age<3100) g.DrawImageUnscaled(trigger,366,821);
                if (age>=4210 && age<4430) g.DrawImageUnscaled(trigger,1399,1174);
            }
            if (visible)
            {
                int x=Hit.X-Bounds.Left, y=Hit.Y-Bounds.Top;
                if (Mode=="region-out") x=Bounds.Width-42;
                if (Mode=="jumping" && visibleFrames%2==0) x+=28;
                if (Mode=="drift-four" && local) x+=4;
                g.DrawImageUnscaled(trigger,x-(Original==null?0:45),y-(Original==null?0:33));
            }
        }
    }
    void DrawDecoy(Graphics g, Point point)
    {
        Rectangle box=new Rectangle(point.X-5,point.Y-128,10,44);
        Assert(Engine.FishingArea(Bounds.Size,point).Contains(box) &&
               !new Rectangle(1320,308,560,742).IntersectsWith(box),"invalid off-center decoy");
        g.DrawImageUnscaled(trigger,box.X-(Original==null?0:45),box.Y-(Original==null?0:33));
    }
    void Assert(bool ok,string text) { if(!ok) throw new Exception(Mode+": "+text); }
    internal void Execute()
    {
        try
        {
            Desktop.Test=this;
            using(icon=Mode.StartsWith("square-") ? Samples.SkillSquare() : Samples.Skill())
            using(trigger=Original == null ? Samples.Mark() : new Bitmap(Original))
            using(var mark=Samples.Mark())
            {
                IMatcher matcher = Mode=="manual" ? (IMatcher)new TemplateMatcher(mark) : new Exclamation(mark);
                points=Enumerable.Range(0,pointCount).Select(i=>new Point(55+i*115,70+i*48)).ToArray();
                bool gameGuard=CenterSignal || Mode.StartsWith("guard-") || Mode=="recover-recheck" || Mode=="drift-four";
                if (CenterSignal) points = new[] {new Point(1418,376),new Point(1279,451),new Point(2620,780)};
                bool unstable=Mode=="duplicate" || Mode=="moving-icon" || Mode=="lost-icon";
                bool linked=Mode.StartsWith("square-") || Mode=="count" || Mode=="persistent" ||
                            unstable || NeedsToggle || conflict;
                Runner=new Engine(new Target(),Bounds.Size,points,key,limit,duration,matcher,Mode=="manual"?100:gameGuard?95:90,
                                  linked,Mode=="stop-f9"?0x78:Mode=="b-stop-conflict"?'B':0x77,koreanAvailable:Mode=="scoped",
                                  castGuardMs:gameGuard?2000:800,centerSignal:CenterSignal);
                bool reject=unstable || missing || conflict || Mode=="focus-icon";
                bool obstructed=Mode=="all-covered" || Mode=="refused" || Mode=="blocked-response" ||
                                Mode=="focus-loss" || Mode=="manual-motion" || Mode=="cover-after";
                string failure=null;
                Thread stop=null;
                if(Mode=="stop-wait" || Mode=="stop-cooldown")
                {
                    stop = new Thread(delegate() { Thread.Sleep(Mode=="stop-cooldown"?1850:550); Runner.Stop(); });
                    stop.Start();
                }
                try { Runner.Run(); }
                catch(InvalidOperationException ex)
                {
                    if(!reject && !obstructed && Mode!="window-shift")throw;
                    failure=ex.Message;
                    Console.WriteLine(Mode+" blocked: "+failure);
                }
                if (stop!=null) stop.Join();
                Assert((failure!=null)==(reject||obstructed||Mode=="window-shift"),"expected rejection");
                Assert(!Pressed && Events.Count==2*Runner.Total,"key not released");
                bool discarded=Mode=="vanished-on-aim" || Mode=="covered-on-aim";
                Assert(Movements.Count==Runner.Total-Runner.Cycles+((discarded || Mode=="manual-motion" || Mode=="cover-after" || Mode=="cast-lock")?1:0),"wrong number of cursor moves");
                if (NeedsToggle)
                {
                    Assert(toggleDown>=0 && ToggleUp>=toggleDown,"missing B press and release");
                    Assert(iconFrames==(interrupted?1:missing?2:3),"wrong number of startup captures "+iconFrames);
                    if (interrupted)
                    {
                        Assert(Runner.Total==0 && Runner.Cycles==0,"cast after interruption");
                        if (Mode!="timed-icon")
                            Assert(Runner.Elapsed-ToggleUp>=150 && Runner.Elapsed-ToggleUp<500,"late startup interruption");
                    }
                    else Console.WriteLine("PASS {0} B release to retry {1} ms",Mode,retryDelay);
                }
                else if (linked && !reject) Assert(iconFrames==2,"icon must be checked twice");
                if (conflict) Assert(!Runner.Cancelled && iconFrames==1 && failure.Contains("B"),"shortcut conflict was not reported before sending B");
                if (missing) Assert(failure.Contains("B") && failure.Contains("3초"),"no guidance after retry");
                if (Mode=="lost-icon") Assert(iconFrames==2,"missing unstable second icon frame");
                if (Mode=="manual") Assert(iconFrames==0,"manual key unexpectedly checked an icon");
                for (int i=0;i<Events.Count;++i)
                {
                    var e=Events[i];
                    Assert(e.Key==key && e.Released==(i%2==1),"wrong key or transition");
                    if (Mode=="cast-lock")
                    {
                        Point actual = new Point(FirstProbe.X+1,FirstProbe.Y+1);
                        Point center = new Point(Bounds.X+Bounds.Width/2,Bounds.Y+Bounds.Height/2);
                        Assert(e.Cursor==(i==1?center:actual),"cursor did not return to the captured key-down point");
                        continue;
                    }
                    Assert(points.Any(p=>p.X+Bounds.X==e.Cursor.X&&p.Y+Bounds.Y==e.Cursor.Y),"point not selected");
                    Assert(Events[i-i%4].Cursor==e.Cursor,"different point within pair");
                    if (i%4==0 && i>0)
                    {
                        long gap=Movements[i/4]-Events[i-1].Time;
                        Assert(e.Cursor!=Events[i-1].Cursor,"repeated consecutive point");
                        Assert(gap>=7000 && gap<7600,"wrong cooldown "+gap);
                    }
                }
                if (reject) Assert(Events.Count==0,"key sent for bad read");
                else if (Mode=="window-shift")
                {
                    Assert(Runner.Total==1 && captures>0 && Runner.Elapsed-Events[1].Time>=250 &&
                        Runner.Elapsed-Events[1].Time<650,"moved window did not stop image waiting");
                }
                else if (Mode=="cast-lock")
                {
                    Assert(castDecoys>=2 && Runner.Cycles==1 && Runner.Total==2,"did not wait for central mark after camera jump");
                    Assert(Events[2].Time-Events[1].Time>=3155 && Movements[1]-Events[1].Time>=3100,"reacted to original cast decoy");
                    Assert(points.Any(p=>p.X+Bounds.X==FirstProbe.X && p.Y+Bounds.Y==FirstProbe.Y),"cast changed to center");
                    Assert(Runner.History.Any(line=>line.Contains("X 1320") && line.Contains("Y 308")),"missing central area log");
                }
                else if (Mode=="double-center")
                {
                    Assert(Runner.Cycles==2 && Runner.Total==4 && Runner.Samples.Length==2,"center must stay fixed for two different casts");
                    Assert(Events[2].Time-Events[1].Time>=2255 && Events[6].Time-Events[5].Time>=2255,"reacted before central marks");
                }
                else if (obstructed)
                {
                    Assert(Runner.Total==(Mode=="blocked-response"?1:0),"input during obstruction");
                    Assert(Mode=="focus-loss" || Enumerable.Range(1,pointCount).Any(i=>failure.Contains(i+"번 위치")),"missing position number");
                    if (Mode=="refused")
                        Assert(Refusals>pointCount && Refusals<40 && failure.Contains("Windows 오류 5"),"refusal detail");
                    if (Mode=="manual-motion" || Mode=="focus-loss" || Mode=="blocked-response")
                        Assert(Probes.Count==1,"changed points during response or user intervention");
                    else Assert(Probes.Count==pointCount,"did not check each point");
                    if (Mode=="blocked-response")
                        Assert(BlockedAt>=1100 && Runner.Elapsed-BlockedAt>=450 && Runner.Elapsed-BlockedAt<1100,"response retry");
                    else if (Mode!="focus-loss" && Mode!="manual-motion")
                        Assert(Runner.Elapsed>=450 && Runner.Elapsed<1100,"unbounded retry");
                }
                else if (Mode=="stop-retry" || Mode=="timed-retry" || interrupted) Assert(Runner.Total==0,"retry ignored stop");
                else if (Mode=="region-in")
                    Assert(Runner.Cycles==1 && Runner.Total==2 && Runner.History.Any(line =>
                        line.Contains("2회 확인") && line.Contains("X " + (Hit.X-Bounds.Left))),"positive region or coordinates");
                else if (Mode=="scoped")
                {
                    Assert(castDecoys>=2 && otherFrames>=2,"missing off-center decoys");
                    Assert(Runner.Total==2 && Runner.Cycles==1 && Runner.Samples.Length==1,"wrong scoped reaction count");
                    long delay = Events[2].Time-Events[1].Time-4600;
                    Assert(delay>=55 && delay<250,"reaction outside visible signal "+delay);
                    Console.WriteLine("PASS scoped reaction within "+delay+" ms");
                }
                else if (Mode=="short-bite")
                    Assert(Runner.Cycles==1 && Runner.Total==2 && Events[2].Time-Events[1].Time<1230,"missed short mark");
                else if (Mode=="guard-mark" || Mode=="recover-recheck" || Mode=="drift-four")
                {
                    Assert(Runner.Total==2 && Runner.Cycles==1 && localHits>0,"no confirmed bite");
                    long onset=Mode=="guard-mark"?1900:2200;
                    long age=Events[2].Time-Events[1].Time;
                    Assert(age>=2000 && age-onset>=55 && age-onset<500,"reaction outside safe window "+age);
                    if (Mode=="guard-mark") Assert(firstHit-Events[1].Time<2000,"did not exercise guard boundary");
                    if (Mode=="recover-recheck") Assert(droppedRecheck,"did not drop first confirmation");
                    Console.WriteLine("PASS {0} response {1} ms after onset",Mode,age-onset);
                }
                else if (Mode=="guard-old" || Mode=="guard-gone")
                    Assert(visibleFrames>=3 && Runner.Total==1 && Runner.Cycles==0,"reacted to stale or vanished guard marker");
                else if (Mode=="square-bound" || Mode=="square-no-label" || Mode=="square-restored")
                    Assert(Runner.Key==key && Runner.Cycles==1 && Runner.Total==2 && captures>=3,"bound key after square verification");
                else if (Mode=="count"||Mode=="manual"||Mode=="partial")
                {
                    if(Mode=="partial") Assert(!Events.Any(e=>e.Cursor==FirstProbe) && Movements[0]>=450,"covered point used");
                    Assert(Runner.Total==4 && Runner.Cycles==2,"two cycles");
                    Assert(Runner.History.Count(line=>line.Contains("감지 범위 고정"))==2,"expected one lock per cast");
                    Assert(Runner.History.Count(line=>line.Contains("2회 확인"))==2 &&
                        Runner.History.Count(line=>line.Contains("7초 대기 후"))==1,"wrong action history");
                    Assert(Events[2].Time-Events[1].Time>=1100 && Events[6].Time-Events[5].Time>=1100,"premature trigger");
                    Assert(Runner.Elapsed-Events[7].Time<200 && !Runner.Cancelled,"count did not stop immediately");
                    Console.WriteLine(Mode+" "+string.Join(" | ",Events)+"; post-release cooldown="+(Movements[1]-Events[3].Time));
                }
                else if (Mode=="persistent" || Mode=="flicker")
                    Assert(Runner.Total==3 && Runner.Cycles==1,"persistent mark retriggered");
                else if (Mode=="stop-cooldown" || Mode=="timed-cooldown")
                    Assert(Runner.Total==2 && Runner.Cycles==1,"cooldown leaked");
                else Assert(Runner.Total==1 && Runner.Cycles==0,"unexpected response to absent mark");
                if (Mode=="region-out") Assert(visibleFrames>=3 && Runner.Total==1,"outside mark triggered");
                if (Mode=="one-frame") Assert(visibleFrames==1 && Runner.History.Any(line=>line.Contains("입력 생략")),"single-frame fixture");
                if (Mode=="jumping" || Mode=="early-flash") Assert(visibleFrames>=3,"insufficient simulated hits");
                if (discarded) Assert(fullHits>=1,"missing reaction attempt");
                if (Mode=="temporary-cover") Assert(FirstProbe==Events[0].Cursor && Movements[0]>=180,"temporary cover not retried");
                if (Mode=="temporary-refusal") Assert(Refusals==1 && Probes.Count==1,"temporary refusal not retried");
                if (Mode.StartsWith("stop-"))
                {
                    Assert(Runner.Cancelled && Runner.Elapsed<(Mode=="stop-cooldown"?2100:750),"stop latency");
                    if (Mode=="stop-f9" || Mode=="stop-retry") Assert(Runner.Elapsed>=300 && Runner.Elapsed<500,"stop F9 latency");
                }
                if (duration>0 && limit==0 && !Mode.StartsWith("stop-") && !reject && !obstructed)
                    Assert(Runner.Elapsed>=duration && Runner.Elapsed<duration+300 && !Runner.Cancelled,"duration");
                Console.WriteLine("PASS {0}: t={1} ms, keys={2}, cycles={3}, frames={4}",Mode,Runner.Elapsed,Runner.Total,Runner.Cycles,captures);
            }
        }
        catch(Exception ex){Failure=ex;Console.WriteLine(ex);}
    }
    static void Deadline()
    {
        var s=new Schedule(3,2,0,new Random(1));
        var hit=new Rectangle(10,20,10,44);
        s.Record(0,false);
        s.Observe(Rectangle.Empty,60);
        s.Observe(Rectangle.Empty,850);
        if(!s.Observe(hit,2260) || s.Confirm(hit,2350)) throw new Exception("late bite accepted at 1500ms");
        s.Observe(Rectangle.Empty,2400);
        s.Observe(Rectangle.Empty,2700);
        if(!s.Observe(hit,2720) || !s.Confirm(hit,2780)) throw new Exception("fresh bite not confirmed");
        s.Record(2820,true);
        if (!s.Failed(3200) || s.Cycles!=0 || s.Failed(3500) || s.CanStart(6199) || !s.CanStart(6200))
            throw new Exception("incorrect failure delay or count");
        Console.WriteLine("PASS reaction deadline and failed cooldown");
    }

    static void MissionResults()
    {
        var s = new Schedule(3,2,0,new Random(3),checkLastResult:true);
        if (s.MissionCompleted(0)) throw new Exception("notice counted before a cast");
        s.Record(100,false);
        var hit = new Rectangle(10,20,10,44);
        s.Observe(Rectangle.Empty,110);
        s.Observe(Rectangle.Empty,620);
        if (!s.Observe(hit,1200) || !s.MissionCompleted(1230) || s.Confirm(hit,1280))
            throw new Exception("mission did not cancel a pending bite");
        if (s.MissionCompleted(1300) || s.Failed(2000) || s.CanStart(8229) || !s.CanStart(8230) ||
            s.Cycles!=1 || s.Total!=1 || s.CheckingLastResult)
            throw new Exception("early retry or duplicate result after mission");
        s.Record(8300,false);
        if (!s.Failed(9100) || s.MissionCompleted(9400) || s.Cycles!=1 || !s.CanStart(12100))
            throw new Exception("second failure lost the previous mission");
        s.Record(12200,false);
        if (!s.MissionCompleted(13000) || !s.IsDone(13000) || s.CanStart(20000) || s.Total!=3 || s.Cycles!=2)
            throw new Exception("goal reached by mission did not stop");

        var timed = new Schedule(3,0,4500,new Random(2));
        timed.Record(50,false);
        if (!timed.MissionCompleted(700) || !timed.IsDone(4500) || timed.CanStart(7700))
            throw new Exception("mission overran time limit");
        Console.WriteLine("PASS mission priority, 7s delay, failure retry, count and time limits");
    }

    static void NoResult()
    {
        var s = new Schedule(3,2,0,new Random(4),checkLastResult:true);
        s.Record(100,false);
        if (!s.MissionCompleted(800) || s.ExpireCast(20100))
            throw new Exception("expired completed mission");
        s.Record(8100,false);
        if (s.ExpireCast(28099) || !s.ExpireCast(28100) || !s.CanStart(28100) ||
            s.Cycles!=1 || s.Total!=2 || s.ExpireCast(28200) || s.MissionCompleted(28220))
            throw new Exception("no-result guard lost count, fired early or fired twice");
        s.Record(28300,false);
        var hit = new Rectangle(10,20,10,44);
        s.Observe(Rectangle.Empty,47000);
        s.Observe(Rectangle.Empty,48260);
        if (!s.Observe(hit,48298) || s.ExpireCast(48300) || !s.Confirm(hit,48361))
            throw new Exception("late but valid bite lost to recast");
        s.Record(48403,true);
        if (s.ExpireCast(48405) || s.Cycles!=2 || s.Total!=4 || !s.CheckingLastResult)
            throw new Exception("deadline overrode a completed bite");

        var timed = new Schedule(3,0,20001,new Random(5));
        timed.Record(1,false);
        if (timed.ExpireCast(20001) || timed.CanStart(20001))
            throw new Exception("timeout overrode duration");
        timed = new Schedule(3,0,0,new Random(6));
        timed.Record(100,false);
        if (!timed.Failed(20100) || timed.ExpireCast(20100) || timed.CanStart(23099) || !timed.CanStart(23100))
            throw new Exception("timeout overrode known failure");
        Console.WriteLine("PASS 20s without result, pending bite, failure and stop priorities");
    }

    static void Shuffle()
    {
        for(int n=3;n<=5;n++)
        for(int seed=0;seed<100;seed++)
        {
            int previous=-1;
            var s=new Schedule(n,0,0,new Random(seed));
            for(int round=0;round<1000;round++)
            {
                int mask=0;
                for(int i=0;i<n;i++)
                {
                    int index=s.NextPoint();
                    if(index<0||index>=n||index==previous)throw new Exception("point order");
                    mask|=1<<index;
                    previous=index;
                }
                if(mask!=(1<<n)-1)throw new Exception("shuffle");
            }
        }
        Console.WriteLine("PASS 300,000 rounds of 3..5 points");
    }
    public static int Main(string[] args)
    {
        try { MarkRules.Verify(); Deadline(); MissionResults(); NoResult(); }
        catch(Exception ex) { Console.WriteLine("FAIL: " + ex.Message); return 1; }
        Console.WriteLine("PASS gold mark shape and false positive tests");
        Original=args.Length > 0 ? args[0] : null;
        Scenario[] cases={
            new Scenario("scoped",3,1,9000,'A'),
            new Scenario("double-center",3,2,13500,'A'),
            new Scenario("cast-lock",3,1,5000,'A'),new Scenario("window-shift",3,1,1800,'A'),
            new Scenario("guard-mark",3,1,3700,'A'),new Scenario("guard-old",3,0,3200,'A'),
            new Scenario("guard-gone",3,0,2800,'A'),new Scenario("recover-recheck",3,1,3500,'A'),
            new Scenario("drift-four",3,1,3500,'A'),
            new Scenario("two-frames-flash",3,0,2100,'A'),
            new Scenario("short-bite",3,1,2400,'A'),
            new Scenario("region-in",3,1,2600,'A'),new Scenario("region-out",3,0,2300,'A'),
            new Scenario("count",3,2,0,'Z'), new Scenario("manual",5,2,0,'Q'),
            new Scenario("persistent",4,0,10300,'A'),new Scenario("flicker",4,0,10300,'S'),
            new Scenario("absent",5,0,8000,'A'),new Scenario("cover-trigger",4,0,2300,'B'),
            new Scenario("already-visible",3,0,2300,'A'),new Scenario("one-frame",3,0,2300,'A'),
            new Scenario("early-flash",3,0,2300,'A'),new Scenario("early-stays",3,0,2300,'A'),
            new Scenario("short-clear",3,0,2300,'A'),new Scenario("jumping",3,0,2300,'A'),
            new Scenario("vanished-on-aim",3,0,2300,'A'),new Scenario("covered-on-aim",3,0,2300,'A'),
            new Scenario("stop-f9",3,0,4000,'X'),new Scenario("stop-wait",4,0,4000,'E'),
            new Scenario("stop-down",4,0,4000,'E'),new Scenario("stop-cooldown",5,0,4000,'A'),
            new Scenario("timed-cooldown",3,0,1950,'Z'),
            new Scenario("duplicate",3,0,1000,'K'),new Scenario("moving-icon",3,0,1000,'K'),
            new Scenario("missing-icon",3,0,5200,'K'),new Scenario("lost-icon",3,0,5200,'K'),
            new Scenario("b-stop-conflict",3,0,5200,'K'),new Scenario("held-b",3,0,5200,'K'),
            new Scenario("stop-icon",3,0,5200,'K'),new Scenario("timed-icon",3,0,600,'K'),
            new Scenario("focus-icon",3,0,5200,'K'),
            new Scenario("square-bound",3,1,2500,'Q'),new Scenario("square-no-label",3,1,2500,'A'),
            new Scenario("square-missing",3,0,5200,'K'),new Scenario("square-restored",3,1,6200,'Q'),
            new Scenario("all-covered",5,0,2500,'A'),new Scenario("partial",3,2,0,'R'),
            new Scenario("temporary-cover",4,0,650,'E'),new Scenario("temporary-refusal",3,0,650,'T'),
            new Scenario("refused",5,0,2500,'A'),new Scenario("manual-motion",4,0,1500,'S'),
            new Scenario("focus-loss",3,0,1500,'A'),new Scenario("blocked-response",3,0,2500,'R'),
            new Scenario("cover-after",4,0,2500,'T'),new Scenario("stop-retry",4,0,2000,'A'),
            new Scenario("timed-retry",3,0,210,'A')
        };
        Thread[] tests=cases.Select(c=>new Thread(c.Execute){IsBackground=true}).ToArray();
        foreach(var t in tests)t.Start();
        Shuffle();
        var clock=Stopwatch.StartNew();
        foreach(var t in tests)
            if(!t.Join(Math.Max(0,15000-(int)clock.ElapsedMilliseconds)))
            {
                Console.WriteLine("FAIL: timeout");
                return 2;
            }
        return cases.Any(c=>c.Failure!=null)?1:0;
    }
}
