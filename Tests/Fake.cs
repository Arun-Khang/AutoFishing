using System;
using System.Collections.Generic;
using System.Drawing;

namespace PointKey
{
    internal sealed class Target {}
    internal sealed class KeyEvent
    {
        public long Time;
        public int Key;
        public Point Cursor;
        public bool Released;
        public override string ToString()
        {
            return Time+"ms "+(char)Key+(Released?" up ":" down ")+Cursor.ToString();
        }
    }
    internal static class Desktop
    {
        [ThreadStatic] public static Scenario Test;
        internal struct Input { public int Key; }
        internal static bool Down(int vk)
        {
            if (vk=='B' && Test.Mode=="held-b") return true;
            if (vk==0x77 && Test.Mode=="stop-icon")
                return Test.ToggleUp>=0 && Test.Runner.Elapsed-Test.ToggleUp>=150;
            return (vk == 0x78 && Test.Mode == "stop-f9" || vk == 0x77 && Test.Mode == "stop-retry") && Test.Runner.Elapsed >= 300;
        }
        internal static Rectangle Bounds(Target t)
        {
            if ((Test.Mode=="focus-loss" && Test.Probes.Count>0) ||
                (Test.Mode=="focus-icon" && Test.ToggleUp>=0 && Test.Runner.Elapsed-Test.ToggleUp>=150))
                throw new InvalidOperationException("대상 창 비활성화");
            if (Test.Mode=="window-shift" && Test.Events.Count==2 && Test.Runner.Elapsed-Test.Events[1].Time>=250)
            {
                Rectangle moved=Test.Bounds;
                moved.Offset(30,15);
                return moved;
            }
            return Test.Bounds;
        }
        internal static Point CursorPosition() { return Test.Cursor; }
        internal static bool At(Point p)
        {
            if ((Test.Mode=="vanished-on-aim" || Test.Mode=="covered-on-aim") &&
                Test.Events.Count==2 && Test.Movements.Count==1) return false;
            if (Test.Mode=="cast-lock") return Math.Abs(Test.Cursor.X-p.X)<=1 && Math.Abs(Test.Cursor.Y-p.Y)<=1;
            return Test.Mode!="manual-motion" && Test.Cursor==p;
        }
        internal static bool BelongsTo(Target t, Point p)
        {
            // Coverage tracks the marker over the current cast rather than a
            // fixed area. The cast point itself remains available for aiming.
            bool covered = Test.Events.Count>=2 && (Test.Mode=="cover-trigger" ||
                (Test.Mode=="covered-on-aim" && Test.Movements.Count>1));
            return Test.Bounds.Contains(p) && !(covered && Test.Hit.Contains(p));
        }
        internal static string PointProblem(Target t, Point p)
        {
            if (Test.Probes.Count == 0) Test.FirstProbe = p;
            Test.Probes.Add(p);
            if (Test.Mode=="blocked-response" && Test.Events.Count>=2 && Test.BlockedAt<0)
                Test.BlockedAt=Test.Runner.Elapsed;
            if (!BelongsTo(t,p) || Test.Mode=="all-covered" || Test.Mode=="stop-retry" ||
                Test.Mode=="timed-retry" || (Test.Mode=="partial" && p==Test.FirstProbe) ||
                (Test.Mode=="temporary-cover" && Test.Runner.Elapsed<180) ||
                (Test.Mode=="blocked-response" && Test.Events.Count>=2) ||
                (Test.Mode=="cover-after" && Test.Movements.Count>0))
                return "시험 창에 가려져 있습니다.";
            return null;
        }
        internal static string MoveProblem(Point p)
        {
            if (Test.Mode=="refused" || (Test.Mode=="temporary-refusal" && Test.Refusals==0))
            {
                ++Test.Refusals;
                return "Windows 오류 5";
            }
            Test.Movements.Add(Test.Runner.Elapsed);
            Test.Cursor = p;
            // Windows may land one pixel off the requested point. Re-aims land exactly.
            if (Test.Mode=="cast-lock" && Test.Movements.Count==1) Test.Cursor.Offset(1,1);
            return null;
        }
        internal static void MouseButton(bool up) { throw new Exception("Unexpected click outside a recovery run."); }
        internal static Input ScanCode(Target t, int vk) { return new Input {Key=vk}; }
        internal static bool IsActive(Target t) { return true; }
        internal static void Capture(Rectangle r, Bitmap frame) { Test.Draw(r,frame); }
        internal static void Send(Input input, bool up)
        {
            if (Test.Pressed != up) throw new Exception("key event out of order");
            // B can also be the assigned fishing key after moving to a point.
            if (input.Key=='B' && Test.Movements.Count==0)
            {
                Test.RecordToggle(up);
                Test.Pressed = !up;
                return;
            }
            if (!up) Test.BeforeKeyDown();
            Test.Pressed = !up;
            Test.Events.Add(new KeyEvent{Time=Test.Runner.Elapsed,Key=input.Key,Cursor=Test.Cursor,Released=up});
            if (Test.Mode=="cast-lock" && Test.Events.Count==1)
                Test.Cursor = new Point(Test.Bounds.X+Test.Bounds.Width/2,Test.Bounds.Y+Test.Bounds.Height/2);
            if (Test.Mode == "stop-down" && !up) Test.Runner.Stop();
        }
    }
}
