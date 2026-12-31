using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;

namespace PointKey
{
    // One OCR job at a time. It owns its copy of the frame and never sends input.
    // A late OCR result can't outlive its run or trigger a second dose on an old notice.
    internal sealed class NoticeMonitor
    {
        private readonly KoreanOcr ocr = new KoreanOcr();
        private Task<bool> pending;
        private Rectangle sampledArea;
        private long next;
        private bool suppressed;
        private int cleared;
        private long lastRefill;
        public bool InitialPending { get; private set; }

        public NoticeMonitor()
        {
            if (!KoreanOcr.Available)
                throw new InvalidOperationException("한국어 OCR을 사용할 수 없습니다. Windows에서 한국어 광학 문자 인식을 설치하거나 자동 보충을 꺼 주세요.");
            InitialPending = true;
        }

        public void WaitForClear(long elapsed)
        {
            suppressed = true;
            cleared = 0;
            lastRefill = elapsed;
            next = elapsed + 400;
        }

        public bool Noticed(Target target, Bitmap frame, Rectangle b, long now)
        {
            if (pending != null)
            {
                if (!pending.IsCompleted) return false;
                bool visible = pending.GetAwaiter().GetResult();
                pending = null;
                if (sampledArea != b) { next = now; return false; }
                if (visible)
                {
                    var hit = ocr.LastHit;
                    for (int i=1;i<=5;i+=2)
                    {
                        var point = new Point(b.X+hit.Left+i*hit.Width/6,b.Y+hit.Top+hit.Height/2);
                        if (!Desktop.BelongsTo(target,point)) { visible = false; break; }
                    }
                }
                InitialPending = false;
                if (visible && !suppressed) return true;
                if (suppressed)
                {
                    cleared = visible ? 0 : cleared + 1;
                    if (cleared >= 2 && now - lastRefill > 2000) suppressed = false;
                    if (visible && now - lastRefill > 10000)
                        throw new InvalidOperationException("보충 후에도 부족 알림이 계속 보여 추가 사용을 중단했습니다.");
                }
            }
            if (now < next) return false;
            Desktop.Capture(b,frame);
            var snapshot = frame.Clone(new Rectangle(Point.Empty,frame.Size),PixelFormat.Format32bppRgb);
            sampledArea = b;
            next = now + 375;
            pending = Task.Run(delegate {
                using (snapshot) return ocr.Insufficient(snapshot);
            });
            return false;
        }
    }

    internal sealed partial class Engine
    {
        private Rectangle dialogBounds;
        private void StillHere(bool holding)
        {
            if (Finished()) throw new OperationCanceledException();
            if (Check(holding) != dialogBounds)
                throw new InvalidOperationException("보충 중 창 위치가 바뀌어 중단했습니다.");
        }

        private void Delay(int ms, bool holding = false)
        {
            long until = Elapsed + ms;
            do
            {
                StillHere(holding);
                int left = (int)(until-Elapsed);
                if (left <= 0) return;
                Thread.Sleep(Math.Min(15,left));
            } while (true);
        }

        private void Snap(Bitmap frame)
        {
            StillHere(false);
            Desktop.Capture(dialogBounds,frame);
            StillHere(false);
        }

        private Point ScreenPosition(Point p, Rectangle allowed)
        {
            if (!allowed.Contains(p) || p.X<0 || p.Y<0 || p.X>=size.Width || p.Y>=size.Height)
                throw new InvalidOperationException("보충 버튼이 허용된 영역 밖에 있어 클릭하지 않았습니다.");
            var screen = new Point(dialogBounds.X+p.X,dialogBounds.Y+p.Y);
            string problem = Desktop.PointProblem(target,screen);
            if (problem != null) throw new InvalidOperationException("보충 위치 · "+problem);
            return screen;
        }

        private void Aim(Point p, Rectangle allowed, bool holding)
        {
            StillHere(holding);
            var point = ScreenPosition(p,allowed);
            string error = Desktop.MoveProblem(point);
            if (error != null) throw new InvalidOperationException(error);
            Delay(holding ? 13 : 45, holding);
            if (!Desktop.At(ScreenPosition(p,allowed)))
                throw new InvalidOperationException("보충 중 커서가 움직여 중단했습니다.");
        }

        private void MouseAction(Point start, Point end, Rectangle allowed, Func<bool> recheck)
        {
            Aim(start,allowed,false);
            if (!recheck()) throw new InvalidOperationException("클릭 직전에 보충 화면이 바뀌어 중단했습니다.");
            StillHere(false);
            if (!Desktop.At(ScreenPosition(start,allowed)))
                throw new InvalidOperationException("보충 중 커서가 움직여 중단했습니다.");
            StillHere(false);
            Desktop.MouseButton(false);
            try
            {
                Delay(48,true);
                if (start != end)
                {
                    // Each interpolated point is checked independently, including the endpoint.
                    for (int i=1; i<=16; ++i)
                    {
                        Point step = new Point(start.X+(end.X-start.X)*i/16,start.Y+(end.Y-start.Y)*i/16);
                        Aim(step,allowed,true);
                    }
                    Delay(70,true);
                }
            }
            finally { Desktop.MouseButton(true); }
            // Allow the input queue to process the button release.
            Thread.Sleep(14);
            Delay(106);
        }

        private static bool Close(Point a, Point b) { return Math.Abs(a.X-b.X)<=2 && Math.Abs(a.Y-b.Y)<=2; }

        private static bool SameRow(PotionFinder finder,Bitmap frame,Rectangle previous)
        {
            Rectangle check;
            return finder.FindRow(frame,out check) && Close(check.Location,previous.Location)
                && Math.Abs(check.Right-previous.Right)<=3 && Math.Abs(check.Bottom-previous.Bottom)<=3;
        }

        private void Until(Func<bool> complete, int timeoutMs, string error)
        {
            long deadline = Elapsed + timeoutMs;
            do
            {
                StillHere(false);
                if (complete()) { StillHere(false); return; }
                Delay(90);
            } while (Elapsed < deadline);
            throw new InvalidOperationException(error);
        }

        // Only used for confirmation if the client closes the dialog itself.
        // The fixed icon, number glyphs and the plus button are excluded.
        private static double Energy(Bitmap frame,Point plus,int width)
        {
            double scale = width/191.0;
            int left = Math.Max(0,plus.X-(int)(143*scale)), right = Math.Min(frame.Width,plus.X-(int)(14*scale));
            int y0 = Math.Max(0,plus.Y-(int)(5*scale)), y1 = Math.Min(frame.Height,plus.Y+(int)(5*scale));
            int green = 0,total = 0;
            for (int y=y0;y<y1;++y) for (int x=left;x<right;++x)
            {
                Color c=frame.GetPixel(x,y);
                if (c.G>55 && c.G>c.R+18 && c.G>c.B+14) ++green;
                ++total;
            }
            return green/(double)Math.Max(1,total);
        }

        private void ConfirmOverflow(PotionFinder finder, Bitmap frame, Rectangle button)
        {
            if (!VisibleInGame(dialogBounds,button))
                throw new InvalidOperationException("최대 회복량 초과 창의 사용 버튼이 가려져 보충을 멈췄습니다.");

            // The right side of the left button leaves both labels visible on hover.
            var click=new Point(button.Left+button.Width*86/100,button.Top+button.Height/2);
            state = "최대 회복량 초과 확인";
            MouseAction(click,click,button,delegate {
                Snap(frame);
                Rectangle current;
                return finder.FindOverflow(frame,out current) && current.Contains(click) &&
                    Close(current.Location,button.Location) && Math.Abs(current.Right-button.Right)<=3 &&
                    Math.Abs(current.Bottom-button.Bottom)<=3 && VisibleInGame(dialogBounds,current);
            });
            Log("최대 회복량 초과  ·  확인 창의 사용 버튼 한 번 클릭");
        }

        private void Replenish(Rectangle initial,Bitmap frame)
        {
            dialogBounds = initial;
            var surface = new Rectangle(Point.Empty,initial.Size);
            var finder = new PotionFinder();
            Point open = Point.Empty;
            state = "생명의 기운 확인";
            Until(delegate {
                Snap(frame);
                return finder.FindBar(frame,out open);
            }, 2400, "생명의 기운 표시와 + 버튼을 찾지 못해 보충을 중단했습니다.");
            double before = Energy(frame,open,finder.LastBarWidth);
            int? beforeUse = ReadEnergy(initial,frame);
            MouseAction(open,open,surface,delegate {
                Snap(frame);
                Point again;
                return finder.FindBar(frame,out again) && Close(open,again);
            });

            state = "중급 물약 확인";
            Rectangle row=Rectangle.Empty;
            Point knob=Point.Empty, right=Point.Empty;
            Until(delegate {
                Snap(frame);
                return finder.FindRow(frame,out row) && surface.Contains(row)
                    && finder.FindSlider(frame,row,out knob,out right);
            }, 3600, "중급 생명의 기운 회복물약 칸과 수량 막대를 확인하지 못했습니다. 다른 물약은 사용하지 않았습니다.");
            if (!row.Contains(knob) || !row.Contains(right) || right.X+2 < knob.X)
                throw new InvalidOperationException("중급 물약 수량 막대의 범위를 확인하지 못했습니다.");
            if (!finder.IsMaximum(frame,row))
            {
                state = "중급 물약 최대 수량 선택";
                MouseAction(knob,right,row,delegate {
                    Snap(frame);
                    Point a,z;
                    return SameRow(finder,frame,row) && finder.FindSlider(frame,row,out a,out z)
                        && Close(a,knob) && Close(z,right);
                });
            }

            state = "사용 버튼 확인";
            Point use=Point.Empty;
            Until(delegate {
                Snap(frame);
                return SameRow(finder,frame,row) && finder.IsMaximum(frame,row)
                    && finder.FindUse(frame,row,out use) && row.Contains(use);
            }, 2700, "중급 물약 최대 수량 또는 활성화된 사용 버튼을 확인하지 못했습니다. 보유량을 확인하세요.");
            state = "중급 물약 사용";
            MouseAction(use,use,row,delegate {
                Snap(frame);
                Point button;
                if (!SameRow(finder,frame,row) || !finder.IsMaximum(frame,row)
                    || !finder.FindUse(frame,row,out button) || !Close(use,button)) return false;
                if (Totals != null) Totals.BeforeUse(beforeUse);
                return true;
            });

            // A second Use button belongs to a separate, optional prompt.
            // It can cover the entire potion row. Never click either button twice.
            bool stillOpen=false, confirmed=false, recoverySeen=false;
            state = "보충 결과 확인";
            for (;;)
            {
                int stable=0;
                bool warningSeen=false;
                Rectangle button=Rectangle.Empty;
                long settle=Elapsed+350;
                Until(delegate {
                    Snap(frame);
                    Rectangle candidate;
                    if (finder.FindOverflow(frame,out candidate))
                    {
                        stable=0;
                        if (confirmed) return false;
                        if (!warningSeen && candidate.IsEmpty)
                            Log("회복 확인 창  ·  문구 또는 버튼이 불분명해 클릭하지 않고 다시 확인합니다.");
                        warningSeen=true;
                        if (candidate.IsEmpty) return false;
                        button=candidate;
                        return true;
                    }
                    // An unreadable prompt is never permission to send Esc.
                    if (warningSeen || Elapsed<settle) return false;
                    Point a=Point.Empty,z=Point.Empty,plus,unused;
                    bool rowVisible=SameRow(finder,frame,row);
                    bool slider=rowVisible && finder.FindSlider(frame,row,out a,out z);
                    bool reset=slider && a.X<z.X-row.Width*.12 && !finder.IsMaximum(frame,row)
                        && !finder.FindUse(frame,row,out unused);
                    bool filled=finder.FindBar(frame,out plus) && Close(open,plus)
                        && Energy(frame,plus,finder.LastBarWidth)>before+.05;
                    // The bar can be hidden until Esc. After a confirmed prompt
                    // we may close the original row and check the bar afterwards.
                    if (!reset && !filled && !(confirmed && slider)) { stable=0; return false; }
                    if (stillOpen!=rowVisible || recoverySeen!=(reset || filled)) stable=0;
                    stillOpen=rowVisible;
                    recoverySeen=reset || filled;
                    return ++stable>=2;
                },4500,confirmed ? "확인 창이 닫히거나 보충된 것을 확인하지 못해 추가 입력 없이 멈췄습니다." :
                    "중급 물약 사용 결과가 불분명해 재사용하지 않고 멈췄습니다. 게임에서 보충 상태를 확인하세요.");
                if (button.IsEmpty) break;
                ConfirmOverflow(finder,frame,button);
                confirmed=true;
                state="보충 결과 확인";
            }

            if (stillOpen)
            {
                Snap(frame);
                Rectangle prompt;
                if (finder.FindOverflow(frame,out prompt) || !SameRow(finder,frame,row) || !VisibleInGame(dialogBounds,row))
                    throw new InvalidOperationException("보충 창이 바뀌어 Esc를 보내지 않았습니다.");
                var escape = Desktop.ScanCode(target,0x1b);
                StillHere(false);
                Desktop.Send(escape,false);
                try { Delay(45); } finally { Desktop.Send(escape,true); }
                Log("보충 창  ·  Esc 한 번 입력");
                Delay(180);
            }
            state = "보충 창 닫힘 확인";
            Until(delegate {
                Snap(frame);
                Point plus;
                Rectangle other,prompt;
                return !finder.FindOverflow(frame,out prompt) && !finder.FindRow(frame,out other) &&
                    finder.FindBar(frame,out plus) && Close(open,plus) &&
                    (recoverySeen || Energy(frame,plus,finder.LastBarWidth)>before+.05);
            }, 3200, "보충 결과와 물약 창 닫힘을 확인하지 못해 낚시를 재개하지 않았습니다.");
            if (Totals != null)
            {
                int? afterUse = ReadEnergy(initial,frame,beforeUse,8);
                Totals.AfterUse(afterUse);
                Log("기운 회복  ·  사용 전 " + SessionTotals.Number(beforeUse) + "  ·  사용 후 " +
                    SessionTotals.Number(afterUse) + "  ·  누적 회복 " + SessionTotals.Number(Totals.Recovered));
            }
        }
    }
}
