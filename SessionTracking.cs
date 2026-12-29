using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;

namespace PointKey
{
    internal sealed partial class Engine
    {
        internal SessionTotals Totals { get; private set; }
        private bool startedMeasurement;
        private int energyBarWidth;
        private string EnergyIssue
        {
            get
            {
                if (!koreanAvailable) return "한국어 OCR 필요";
                if (energyBarWidth == 0) return "기운 바 가림 확인";
                return energyBarWidth < 153 ? "숫자 판독 불가 · 게임 UI를 키워 주세요" : "기운 숫자 가림·선명도 확인";
            }
        }
        internal bool HasMeasurements { get { return startedMeasurement; } }

        // Use wall time here. The fishing timer is paused during inventory checks.
        private void EnsureSession(Rectangle bounds, bool held = false)
        {
            if (cancelled || Desktop.Down(stopKey)) { cancelled = true; throw new OperationCanceledException(); }
            if (Check(held) != bounds)
                throw new InvalidOperationException("집계 중 대상 창이 이동해 멈췄습니다.");
        }

        private void PauseForUi(Rectangle bounds, int milliseconds, bool held = false)
        {
            var watch = Stopwatch.StartNew();
            do
            {
                EnsureSession(bounds,held);
                if (watch.ElapsedMilliseconds >= milliseconds) break;
                Thread.Sleep(12);
            } while (true);
        }

        private bool VisibleInGame(Rectangle window, Rectangle local)
        {
            if (local.Width < 1 || local.Height < 1 || !new Rectangle(Point.Empty,window.Size).Contains(local)) return false;
            for (int i = 1; i < 6; i += 2)
                if (!Desktop.BelongsTo(target,new Point(window.X+local.Left+local.Width*i/6,
                    window.Y+local.Top+local.Height/2))) return false;
            return true;
        }

        // Read only. Even after a manual stop we can take a final energy reading
        // if the same game window is still visible. No inventory input then.
        private int? ReadEnergy(Rectangle window, Bitmap frame, int? mustExceed = null, int attempts = 4)
        {
            energyBarWidth = 0;
            if (!koreanAvailable || Totals == null) return null;
            bool finalRead = cancelled;
            try
            {
                using (var reader = new EnergyReader())
                {
                    int? prior = null;
                    for (int i=0; i<attempts; ++i)
                    {
                        if (!finalRead && cancelled) return null;
                        if (i>0) Thread.Sleep(85);
                        if (!Desktop.IsActive(target) || Desktop.Bounds(target)!=window) break;
                        Desktop.Capture(window,frame);
                        int? next = reader.Read(frame);
                        energyBarWidth = Math.Max(energyBarWidth,reader.BarWidth);
                        if (!Desktop.IsActive(target) || Desktop.Bounds(target)!=window) break;
                        if (!next.HasValue || next <= mustExceed || !VisibleInGame(window,reader.LastArea))
                        { prior = null; continue; }
                        if (next == prior) { energyDigits = reader.LastArea; return next; }
                        prior = next;
                    }
                }
            }
            catch (Exception ex) { Log("기운 판독 생략  ·  " + ex.GetBaseException().Message); }
            return null;
        }

        private void SessionKey(Rectangle window, int key)
        {
            EnsureSession(window);
            if (stopKey == key || Desktop.Down(key)) throw new InvalidOperationException("집계에 필요한 키가 이미 사용 중입니다.");
            var input = Desktop.ScanCode(target,key);
            EnsureSession(window);
            Tap(input);
            PauseForUi(window,160);
        }

        private void SessionFrame(Rectangle window, Bitmap frame)
        {
            EnsureSession(window);
            Desktop.Capture(window,frame);
            EnsureSession(window);
        }

        private Rectangle Locate(Rectangle window, Bitmap frame, Func<Bitmap,Rectangle> find, int wait)
        {
            var elapsed = Stopwatch.StartNew();
            do
            {
                SessionFrame(window,frame);
                Rectangle found = find(frame);
                if (VisibleInGame(window,found)) return found;
                if (elapsed.ElapsedMilliseconds >= wait) break;
                PauseForUi(window,100);
            } while (true);
            return Rectangle.Empty;
        }

        private bool ClickVerified(Rectangle window, Bitmap frame, Rectangle area, Func<Bitmap,Rectangle> verify, bool duringFishing = false)
        {
            EnsureSession(window);
            Point point = new Point(window.Left+area.Left+area.Width/2, window.Top+area.Top+area.Height/2);
            string issue = Desktop.PointProblem(target,point) ?? Desktop.MoveProblem(point);
            if (issue != null) throw new InvalidOperationException("통합 검색 위치  ·  " + issue);
            PauseForUi(window,65);
            Rectangle now = Locate(window,frame,verify,350);
            if (duringFishing && (Finished() || now.IsEmpty)) return false;
            if (!now.Contains(point.X-window.X,point.Y-window.Y) || !Desktop.At(point) ||
                Desktop.PointProblem(target,point) != null)
                throw new InvalidOperationException("클릭 직전에 통합 검색 위치가 바뀌었습니다.");
            EnsureSession(window);
            if (duringFishing && Finished()) return false;
            Desktop.MouseButton(false);
            try { PauseForUi(window,50,true); }
            finally { Desktop.MouseButton(true); }
            PauseForUi(window,180);
            return true;
        }

        private bool WaitForQuery(Rectangle window, Bitmap frame, CrystalReader reader, Rectangle field)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                SessionFrame(window,frame);
                if (VisibleInGame(window,field) && reader.HasSearch(frame,field)) return true;
                PauseForUi(window,100);
            } while (timer.ElapsedMilliseconds < 1000);
            return false;
        }

        private void MeasureStart(Rectangle window, Bitmap frame)
        {
            startedMeasurement = true;
            state = "시작 기운 확인";
            Totals.Begin(ReadEnergy(window,frame));
            Log("시작 기운  ·  " + SessionTotals.Number(Totals.EnergyStart)
                + (energyDigits.IsEmpty ? "  ·  " + EnergyIssue : "  ·  " + AreaLabel(energyDigits))
                + (energyBarWidth > 0 ? "  ·  기운 바 " + energyBarWidth + "px" : ""));
            if (report != null)
            {
                if (!Totals.EnergyStart.HasValue)
                    report.Set(Preflight.Energy,CheckState.Warning,EnergyIssue);
                else if (Totals.EnergyStart == 0)
                    report.Set(Preflight.Energy,CheckState.Warning,replenish ? "0 · 자동 보충 켜짐" : "0 · 기운 보충 필요");
                else report.Set(Preflight.Energy,CheckState.Pass,SessionTotals.Number(Totals.EnergyStart));
            }
            state = "시작 결정 확인";
            try { Totals.CrystalsStart = SearchInventory(window,frame); }
            catch (InvalidOperationException ex)
            {
                if (report != null) report.Set(Preflight.Crystals,CheckState.Fail,ex.Message);
                throw;
            }
            if (report != null)
            {
                if (!Totals.CrystalsStart.HasValue)
                    report.Set(Preflight.Crystals,CheckState.Warning,crystalIssue ?? "수량 확인 불가");
                else report.Set(Preflight.Crystals,CheckState.Pass,SessionTotals.Number(Totals.CrystalsStart) + "개 · 귀속 제외");
            }
            Log("시작 생명의 결정 (귀속 제외)  ·  " + SessionTotals.Number(Totals.CrystalsStart));
            EnsureSession(window);
        }

        private void MeasureEnd(Bitmap frame, bool normal)
        {
            if (!startedMeasurement) return;
            try
            {
                if (!Desktop.IsActive(target)) return;
                Rectangle window = Desktop.Bounds(target);
                if (window.Size != size) return;
                if (normal && !cancelled && (sequence.Stage == Phase.Cooldown || sequence.Stage == Phase.MissionComplete))
                {
                    state = "마지막 보상 반영 대기";
                    int settle = (int)Math.Min(7000,sequence.ResumeAt - Elapsed);
                    if (settle > 0)
                    {
                        try
                        {
                            var wait = Stopwatch.StartNew();
                            while (wait.ElapsedMilliseconds < settle)
                            {
                                PauseForUi(window,(int)Math.Min(100,settle-wait.ElapsedMilliseconds));
                                UpdateMeters(true);
                            }
                        }
                        catch (OperationCanceledException) { cancelled = true; }
                    }
                }
                StopMeters();
                state = "종료 기운 확인";
                Totals.End(ReadEnergy(window,frame,null,cancelled ? 2 : 4));
                state = "종료 결정 확인";
                FinishInventory(window,frame,normal);
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception e) { Log("종료 집계 중단  ·  " + e.GetBaseException().Message); }
            finally
            {
                StopMeters();
                Log(Totals.EnergyLine);
                Log(Totals.CrystalLine);
            }
        }
    }
}
