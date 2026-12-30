using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.IO;

namespace PointKey
{
    internal sealed class KeySample
    {
        internal byte[] Image;
        internal string Label;
    }

    // A run gets its own snapshot of the settings. The UI can cancel at any time.
    internal sealed partial class Engine
    {
        private readonly Target target;
        private readonly Point[] points;
        private readonly Size size;
        private readonly Schedule sequence;
        private readonly IMatcher matcher;
        private readonly int threshold;
        private readonly bool requireIcon, centerSignal;
        private readonly bool replenish, koreanAvailable;
        private volatile int failures;
        public int Failures { get { return failures; } }
        private readonly int stopKey;
        private volatile int refills;
        public int Refills { get { return refills; } }
        private readonly Stopwatch clock = new Stopwatch();
        private volatile bool cancelled;
        private volatile int total;
        private volatile int cycles;
        private volatile string state = "준비 중";
        private readonly int vk;
        private Desktop.Input stroke;
        // The cursor controls the cast. LOSTARK recenters the camera, so
        // visual detection has an independent, client-relative anchor.
        private sealed class CastLocation
        {
            internal readonly Point ScreenPoint;
            internal readonly Rectangle Window, Area;

            internal CastLocation(Rectangle window, Point screenPoint, Size markSize, bool centered)
            {
                Window = window;
                ScreenPoint = screenPoint;
                Area = centered ? CenterArea(window.Size,markSize) :
                    FishingArea(window.Size, new Point(screenPoint.X-window.X,screenPoint.Y-window.Y), markSize);
            }
        }

        private CastLocation cast;
        private readonly Size templateSize;
        private readonly Queue<KeySample> samples = new Queue<KeySample>();
        internal KeySample[] Samples { get { return samples.ToArray(); } }

        internal static Rectangle CenterArea(Size size, Size markSize)
        {
            return FishingArea(size,new Point(size.Width/2,size.Height/2),markSize);
        }

        // Restrict the signal to the active point. At window edges shift the
        // rectangle inward so the same buffer can be reused across casts.
        internal static Rectangle FishingArea(Size size, Point anchor, Size? markSize = null)
        {
            Size required = markSize ?? Size.Empty;
            int half = Math.Max(Math.Max(90, size.Height * 20 / 100), (required.Width+1)/2);
            int above = Math.Max(Math.Max(140, size.Height * 28 / 100), (required.Height+1)/2);
            int below = Math.Max(Math.Max(65, size.Height * 25 / 100), (required.Height+1)/2);
            int w = Math.Min(size.Width,2*half), h = Math.Min(size.Height,above+below);
            return new Rectangle(Math.Max(0,Math.Min(size.Width-w,anchor.X-half)),
                Math.Max(0,Math.Min(size.Height-h,anchor.Y-above)),w,h);
        }

        private bool resumed, ignored;
        private int scans, sightings;
        private long lastScan, longestGap;

        private void LogScanSummary()
        {
            if (scans == 0) return;
            Log(string.Format("고정 범위 검사 {0}회  ·  이미지 일치 {1}회  ·  가장 긴 검사 간격 {2}ms",scans,sightings,longestGap));
            scans = sightings = 0;
            lastScan = longestGap = 0;
        }
        private readonly Queue<string> notes = new Queue<string>();
        // Accessed by the UI only after the worker finishes.
        public string[] History { get { return notes.ToArray(); } }

        private void Log(string note, DateTime? recordedAt = null)
        {
            if (notes.Count == 300) notes.Dequeue();
            notes.Enqueue((recordedAt ?? DateTime.Now).ToString("HH:mm:ss.fff") + "    " + note);
        }

        internal static string AreaLabel(Rectangle r)
        {
            return string.Format("X {0}  Y {1}  ·  {2} × {3}",r.X,r.Y,r.Width,r.Height);
        }

        public int Total { get { return total; } }
        public int Cycles { get { return cycles; } }
        public int Key { get { return vk; } }
        public string State { get { return state; } }
        public long Elapsed { get { return clock.ElapsedMilliseconds; } }
        public bool Cancelled { get { return cancelled; } }

        public Engine(Target target, Size size, Point[] points, int keyCode, int limit, long duration,
                      IMatcher matcher, int threshold, bool requireIcon = false,
                      int stopKey = 0x77, bool replenish = false, bool? koreanAvailable = null,
                      Size? markSize = null, int castGuardMs = 2000, bool centerSignal = false,
                      bool trackSession = false)
        {
            if (keyCode <= 0) throw new ArgumentException("입력 키를 지정해 주세요.");
            this.koreanAvailable = koreanAvailable ?? KoreanOcr.Available;
            templateSize = markSize ?? Size.Empty;
            this.stopKey = stopKey; this.replenish = replenish;
            this.target = target; this.size = size; this.points = points; vk = keyCode;
            this.matcher = matcher; this.threshold = threshold; this.requireIcon = requireIcon;
            this.centerSignal = centerSignal;
            if (trackSession && centerSignal) Totals = new SessionTotals();
            sequence = new Schedule(points.Length, limit, duration, new Random(), castGuardMs, this.koreanAvailable);
        }

        public void Stop() { cancelled = true; }

        private bool preparing;
        private bool Finished()
        {
            if (Desktop.Down(stopKey)) cancelled = true;
            return cancelled || (!preparing && sequence.IsDone(Elapsed));
        }

        private Rectangle Check(bool ownsMouse = false)
        {
            Rectangle b = Desktop.Bounds(target);
            if (b.Size != size)
                throw new InvalidOperationException("대상 창 크기가 바뀌었습니다. 원래 크기로 되돌리거나 위치를 다시 지정해 주세요.");
            if (sequence.Stage == Phase.Waiting && b != cast.Window)
                throw new InvalidOperationException("던진 뒤 대상 창이 이동해 감지를 중단했습니다. 창을 고정하고 다시 시작해 주세요.");
            if (Desktop.Down(16) || Desktop.Down(17) || Desktop.Down(18) ||
                Desktop.Down(91) || Desktop.Down(92) || (!ownsMouse && Desktop.Down(1)) || Desktop.Down(2) || Desktop.Down(vk))
                throw new InvalidOperationException("다른 입력이 감지되어 멈췄습니다. 마우스 버튼과 키를 놓고 다시 시작해 주세요.");
            return b;
        }

        private void Tap(Desktop.Input key)
        {
            Desktop.Send(key, false);
            try
            {
                for (int i = 0; i < 4 && !cancelled && Desktop.IsActive(target); ++i) Thread.Sleep(10);
            }
            finally { Desktop.Send(key, true); }
        }

        private void CheckStartingIcon(Bitmap frame, Rectangle initial)
        {
            state = "낚시 아이콘 확인 중";
            if (SkillCheck.TryVerifyTwice(target,frame,Finished) || Finished()) return;

            // The bar shortcut is separate from fishing input and its counters.
            const int barKey = 'B';
            if (stopKey == barKey)
                throw new InvalidOperationException("낚시 아이콘이 없습니다. B로 스킬 바를 전환하려면 중단 키를 변경해 주세요.");
            Desktop.Input toggle = Desktop.ScanCode(target,barKey);
            VerifyPosition(initial);
            if (Desktop.Down(barKey))
                throw new InvalidOperationException("B 키가 이미 눌려 있습니다. 키를 놓은 후 다시 시작해 주세요.");
            if (Finished()) return;
            PrepareBarSwitch(initial,frame);
            if (Finished()) return;
            VerifyPosition(initial);
            Tap(toggle);
            TimeSpan retryAt = clock.Elapsed + TimeSpan.FromSeconds(3);
            state = "B 입력 · 3초 후 아이콘 재확인";
            Log("낚시 아이콘 없음  ·  B 키 한 번 입력  ·  3초 대기");
            while (clock.Elapsed < retryAt)
            {
                if (Finished()) return;
                VerifyPosition(initial);
                Thread.Sleep(10);
            }
            if (Finished()) return;
            VerifyPosition(initial);
            state = "낚시 아이콘 재확인 중";
            Log("낚시 아이콘 재확인");
            bool found = SkillCheck.TryVerifyTwice(target,frame,Finished);
            if (Finished()) return;
            if (!found)
            {
                Log("낚시 아이콘 없음  ·  낚시 시작 취소");
                throw new InvalidOperationException("B 키 입력 3초 후에도 낚시 아이콘이 보이지 않습니다. 스킬 바를 확인해 주세요.");
            }
            Log("낚시 아이콘 확인  ·  지정 키로 낚시 시작");
        }

        // Share one retry budget across the entire opening move. At the end of
        // a shuffled round, avoid testing a skipped point twice, and try the
        // last successful point only if every other point is unavailable.
        private int OpenAtNextPoint(int previous, Bitmap frame)
        {
            long deadline = Elapsed + 450;
            int remaining = (1 << points.Length) - 1;
            int last = previous < 0 ? 0 : 1 << previous;
            string problem = null;
            while (remaining != 0 && !Finished())
            {
                int index = remaining == last ? previous : sequence.NextPoint();
                int bit = 1 << index;
                if ((remaining & bit) == 0 || (index == previous && remaining != last)) continue;
                remaining &= ~bit;
                problem = TryPress(index, false, deadline,frame);
                if (problem == null) return index;
            }
            if (Finished()) return previous;
            throw new InvalidOperationException("지정한 위치를 모두 사용할 수 없습니다. " + problem);
        }

        private void VerifyPosition(Rectangle bounds)
        {
            if (bounds != Check())
                throw new InvalidOperationException("대상 창이 이동해 멈췄습니다. 창을 고정한 뒤 다시 시작해 주세요.");
        }

        private Rectangle FindMark(Rectangle b, Rectangle area, Bitmap surface)
        {
            Rectangle capture = area;
            capture.Offset(b.Location);
            Desktop.Capture(capture,surface);
            Rectangle hit;
            var gold = matcher as Exclamation;
            if (!(gold != null ? gold.TryFind(surface,threshold,b.Height,out hit)
                                : matcher.TryFind(surface,threshold,out hit))) return Rectangle.Empty;
            if (hit.Width <= 0 || hit.Height <= 0 || !new Rectangle(Point.Empty, surface.Size).Contains(hit))
                return Rectangle.Empty;
            hit.Offset(area.Location);
            if (!Desktop.BelongsTo(target,new Point(b.X+hit.X+hit.Width/2,b.Y+hit.Y+hit.Height/2)))
            {
                sequence.ResetMark();
                return Rectangle.Empty;
            }
            return hit;
        }

        private Rectangle Recheck(Rectangle b, out byte[] proof)
        {
            proof = null;
            Rectangle local = sequence.Candidate;
            if (local.IsEmpty) return Rectangle.Empty;
            local.Inflate(20,24);
            local.Intersect(cast.Area);
            using (var sample = new Bitmap(local.Width,local.Height,PixelFormat.Format32bppRgb))
            {
                Rectangle hit = FindMark(b,local,sample);
                if (!hit.IsEmpty && matcher is Exclamation)
                {
                    using (var stream = new MemoryStream())
                    {
                        sample.Save(stream,ImageFormat.Png);
                        proof = stream.ToArray();
                    }
                }
                return hit;
            }
        }

        // A transient splash may hide a single local frame. Allow one
        // recovery, requiring two fresh matching frames at the original spot.
        private Rectangle ConfirmFrame(Rectangle b, out byte[] proof)
        {
            Rectangle hit = Recheck(b,out proof);
            if (!hit.IsEmpty || sequence.Candidate.IsEmpty || !(matcher is Exclamation)) return hit;
            for (int attempt=0; attempt<2; ++attempt)
            {
                long next = Elapsed + (attempt == 0 ? 24 : Schedule.ConfirmationMs);
                if (next >= sequence.RespondBefore) return Rectangle.Empty;
                while (!Finished() && Elapsed < next) Thread.Sleep(3);
                if (Finished()) return Rectangle.Empty;
                VerifyPosition(b);
                hit = Recheck(b,out proof);
                if (!sequence.SameMark(hit)) return Rectangle.Empty;
            }
            Log("한 화면 누락 후 원래 위치에서 느낌표 재확인");
            return hit;
        }

        // Return a point-specific reason only when a different location could
        // help. Loss of focus, user input or cursor interference always stops.
        private string TryPress(int index, bool response, long deadline, Bitmap frame)
        {
            Point relative = points[index];
            Rectangle b = Check();
            Point p = response ? cast.ScreenPoint : new Point(b.X + relative.X, b.Y + relative.Y);
            string label = (index + 1) + "번 위치";
            if (Panel.Contains(relative)) return label + "가 통합 검색에 가려져 있습니다. 검색창을 옆으로 옮겨 주세요.";
            if (!b.Contains(p)) return label + "가 창 밖입니다. 위치를 다시 지정해 주세요.";
            bool moved = false;
            while (!Finished())
            {
                VerifyPosition(b);
                if (moved && !Desktop.At(p))
                    throw new InvalidOperationException(label + "로 이동한 뒤 커서가 바뀌어 멈췄습니다. 마우스를 움직이지 말고 대상 프로그램의 커서 고정을 해제해 주세요.");
                string problem = Desktop.PointProblem(target, p);
                if (problem == null)
                {
                    VerifyPosition(b);
                    if (Finished()) return null;
                    if (moved || (response && Desktop.At(p))) break;
                    problem = Desktop.MoveProblem(p);
                    if (problem == null)
                    {
                        moved = true;
                        if (!response) Thread.Sleep(30);
                        continue;
                    }
                }
                if (Elapsed >= deadline) return label + " · " + problem;
                state = label + " 재확인 중";
                Thread.Sleep(24);
            }
            if (Finished()) return null;
            // Use the normal confirmation interval for the input guard.
            // Always re-check the bite after any inventory verification.
            CheckSkillTarget(b,frame,p,response);
            if (Finished()) return null;
            VerifyPosition(b);
            Rectangle hit = Rectangle.Empty;
            byte[] proof = null;
            if (response)
            {
                while (!Finished() && Elapsed - sequence.FirstSight < Schedule.ConfirmationMs)
                    Thread.Sleep(3);
                if (Finished()) return null;
                VerifyPosition(b);
                hit = ConfirmFrame(b,out proof);
                if (Finished()) return null;
                VerifyPosition(b);
                if (!sequence.Confirm(hit,Elapsed))
                {
                    if (!ignored) Log("추가 입력 생략  ·  표시가 사라지거나 위치 또는 응답 시간이 달라졌습니다.");
                    ignored = true;
                    state = "이미지 대기";
                    return null;
                }
                if (!Desktop.At(p)) throw new InvalidOperationException(label + "에서 커서가 움직여 멈췄습니다.");
                string obstruction = Desktop.PointProblem(target,p);
                if (obstruction != null) return label + " · " + obstruction;
                VerifyPosition(b);
            }
            if (Finished()) return null;
            bool retry = sequence.Stage == Phase.Retrying;
            bool afterMission = sequence.Stage == Phase.MissionComplete;
            bool noResult = sequence.Stage == Phase.NoResult;
            long firstSight = sequence.FirstSight;
            DateTime pressedAt = DateTime.Now;
            long sentAt = Elapsed;
            if (response && sentAt >= sequence.RespondBefore)
            {
                sequence.ResetMark();
                Log("추가 입력 취소  ·  1.5초 응답 시간 초과");
                state = "이미지 대기";
                return null;
            }
            if (!response)
            {
                Point actual = Desktop.CursorPosition();
                if (!b.Contains(actual) || Math.Abs(actual.X-p.X)>1 || Math.Abs(actual.Y-p.Y)>1 ||
                    (actual != p && !Desktop.BelongsTo(target,actual)))
                    throw new InvalidOperationException(label + "에서 던지기 직전에 커서가 이동하거나 가려져 중단했습니다.");
                atCast = lastCrystal;
                cast = new CastLocation(b,actual,templateSize,centerSignal);
            }
            Tap(stroke);
            // Start the seven seconds after key-up, so move/hold time never eats into the wait.
            sequence.Record(Elapsed, response);
            total = sequence.Total;
            cycles = sequence.Cycles;
            state = sequence.CheckingLastResult ? "마지막 실패 문구 확인 중" : response ? "7초 대기" : "이미지 대기";
            string reason = response ? "추가 입력  ·  2회 확인  ·  감지 후 " + (sentAt-firstSight) + "ms  ·  " + AreaLabel(hit) :
                retry ? "실패 3초 후 다시 던지기" : resumed ? "보충 후 다시 던지기" :
                noResult ? "20초 동안 결과 미확인 후 다시 던지기" :
                afterMission ? "길드 미션 달성 7초 후 다음 던지기" :
                cycles == 0 ? "처음 던지기" : "7초 대기 후 다음 던지기";
            Log(string.Format("{0}번 입력  ·  {1}  ·  {2}  (+{3:0.000}초)",total,label,reason,sentAt/1000.0),pressedAt);
            if (response) LogScanSummary();
            if (sequence.CheckingLastResult) Log("목표 횟수 도달  ·  마지막 실패 문구 2초 확인");
            if (!response)
                Log(string.Format("{0}  ·  던진 위치 ({1}, {2})  ·  {3}감지 범위 고정  ·  왼쪽 위 {4}",
                    label,cast.ScreenPoint.X-b.X,cast.ScreenPoint.Y-b.Y,centerSignal ? "게임 창 중앙 " : "",
                    AreaLabel(cast.Area)),pressedAt);
            if (response && proof != null)
            {
                if (samples.Count == 4) samples.Dequeue();
                samples.Enqueue(new KeySample { Image = proof, Label = pressedAt.ToString("HH:mm:ss.fff") +
                    "\n" + label + "  ·  " + hit.Width + " × " + hit.Height + "\nX " + hit.X + "   Y " + hit.Y });
            }
            resumed = ignored = false;
            if (!Finished()) Thread.Sleep(12);
            return null;
        }

        private bool DetectedOutcome(OutcomeMonitor monitor, Rectangle b)
        {
            if (monitor == null) return false;
            FishingOutcome outcome = monitor.Poll(target,b,sequence.CastId,Elapsed);
            if (outcome == FishingOutcome.Failure && sequence.Failed(Elapsed))
            {
                ++failures;
                state = "실패 · 3초 후 재시도";
                Log("실패 감지  ·  3초 대기  ·  " + AreaLabel(monitor.LastHit));
            }
            else if (outcome == FishingOutcome.GreatSuccess && sequence.Stage == Phase.Cooldown)
            {
                Log("일반 낚시 후 길드 미션 달성 확인  ·  추가 집계 생략  ·  " + AreaLabel(monitor.LastHit));
                return false;
            }
            else if (outcome == FishingOutcome.GreatSuccess && sequence.MissionCompleted(Elapsed))
            {
                bool done = sequence.IsDone(Elapsed);
                state = done ? "길드 미션 달성 · 완료" : "길드 미션 달성 · 7초 대기";
                Log("길드 미션 달성 감지  ·  추가 입력 생략  ·  " +
                    (done ? "종료 조건 도달" : "7초 대기") + "  ·  " + AreaLabel(monitor.LastHit));
            }
            else return false;
            cycles = sequence.Cycles;
            LogScanSummary();
            return true;
        }

        // An outcome can appear between OCR polls. Give it priority over a
        // simultaneous bite, then recheck the mark itself before pressing.
        private bool ClearToRespond(OutcomeMonitor monitor, Rectangle b)
        {
            if (monitor == null) return true;
            bool submitted = false;
            long end = Math.Min(sequence.RespondBefore,Elapsed+475);
            while (!Finished() && Elapsed < end)
            {
                VerifyPosition(b);
                if (DetectedOutcome(monitor,b)) return false;
                if (!monitor.Pending)
                {
                    if (submitted) return true;
                    monitor.Sample(b,sequence.CastId,Elapsed,true);
                    submitted = true;
                }
                Thread.Sleep(3);
            }
            sequence.ResetMark();
            if (!Finished()) Log("추가 입력 생략  ·  결과 문구를 제때 확인할 수 없습니다.");
            return false;
        }

        internal void Run()
        {
            if (cancelled) return;
            Rectangle initial = Check();
            if (vk == stopKey) throw new InvalidOperationException("입력 키와 중단 키가 같습니다. 중단 키를 변경해 주세요.");
            stroke = Desktop.ScanCode(target, vk);
            Size buffer = FishingArea(size,Point.Empty,templateSize).Size;
            using (var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb))
            using (var signal = new Bitmap(buffer.Width,buffer.Height,PixelFormat.Format32bppRgb))
            {
                Log((matcher is Exclamation ? "금색 느낌표" : "사용자 이미지") + "  ·  " + threshold +
                    (centerSignal ? "%  ·  게임 창 중앙만 감지" : "%  ·  던진 위치 주변만 감지"));
                if (centerSignal) Log("느낌표와 결과 문구가 없으면 던진 뒤 20초에 다시 던지기");
                OutcomeMonitor outcomes = null;
                bool normal = false;
                preparing = Totals != null || report != null;
                clock.Start();
                try
                {
                    if (report != null) CheckPreparation(initial);
                    if (Finished()) return;
                    if (requireIcon)
                    {
                        try { CheckStartingIcon(frame,initial); }
                        catch (InvalidOperationException ex)
                        {
                            if (report != null) report.Set(Preflight.Icon,CheckState.Fail,ex.Message);
                            throw;
                        }
                        if (Finished()) return;
                        if (report != null) report.Set(Preflight.Icon,CheckState.Pass,"낚시 스킬 확인");
                    }
                    if (preparing)
                    {
                        clock.Reset();
                        if (Totals != null) MeasureStart(initial,frame);
                        if (report != null) CompletePreparation(initial);
                        if (checkOnly || Finished()) return;
                        preparing = false;
                        clock.Start();
                    }
                    FishingStarted = true;
                    StartMeters();
                    var monitor = replenish ? new NoticeMonitor() : null;
                    outcomes = koreanAvailable ? new OutcomeMonitor(centerSignal) : null;
                    Log(outcomes == null ? "한국어 OCR 없음  ·  결과 문구를 읽을 수 없습니다." :
                        "실패 감지 시 3초 후 자동 재시도" + (centerSignal ? "  ·  길드 미션 달성 시 추가 입력 없이 완료" : ""));
                    int last = -1;
                    long nextScan = 0;
                    while (!Finished())
                    {
                        Rectangle b = Check();
                        UpdateMeters();
                        if (outcomes != null && sampler != null)
                            outcomes.SearchPanel = sampler.CrystalsStale ? Rectangle.Empty : Panel;
                        if (DetectedOutcome(outcomes,b)) { nextScan = 0; continue; }
                        if (sequence.CheckingLastResult)
                        {
                            // Keep polling only the result reader. No more casts or
                            // potion actions unless the final result is revoked.
                            if (Elapsed < sequence.CheckUntil)
                                outcomes.Sample(b,sequence.CastId,Elapsed);
                            else if (!outcomes.Pending || Elapsed >= sequence.CheckUntil+475)
                                break;
                            Thread.Sleep(8);
                            continue;
                        }
                        if (sequence.Stage == Phase.Retrying)
                        {
                            if (sequence.CanStart(Elapsed)) last = OpenAtNextPoint(last,frame);
                            else
                            {
                                if (outcomes != null) outcomes.Sample(b,sequence.CastId,Elapsed);
                                Thread.Sleep(8);
                            }
                            continue;
                        }
                        if (monitor != null && monitor.Noticed(target,frame,b,Elapsed))
                        {
                            if (Finished()) break;
                            VerifyPosition(b);
                            LogScanSummary();
                            Log("생명의 기운 부족 문구 확인  ·  보충 시작");
                            if (sampler != null)
                            {
                                UpdateMeters(true);
                                sampler.Pause();
                                UpdateMeters(true);
                            }
                            try { Replenish(b,frame); }
                            catch (OperationCanceledException) { if (Finished()) break; throw; }
                            finally
                            {
                                if (sampler != null && !Finished()) sampler.Resume(Totals.Current,energyDigits);
                            }
                            if (Finished()) break;
                            ++refills;
                            Log("보충 결과 및 창 닫힘 확인");
                            resumed = true;
                            sequence.Recovered(Elapsed);
                            monitor.WaitForClear(Elapsed);
                            state = "보충 완료 · 낚시 재개";
                            nextScan = 0;
                            continue;
                        }
                        if (outcomes != null && outcomes.InitialPending)
                        {
                            outcomes.Sample(b,0,Elapsed);
                            Thread.Sleep(8);
                            continue;
                        }
                        if (monitor != null && monitor.InitialPending) { Thread.Sleep(12); continue; }
                        if (sequence.CanStart(Elapsed))
                        {
                            last = OpenAtNextPoint(last,frame);
                            continue;
                        }
                        bool waiting = last >= 0 && sequence.Stage == Phase.Waiting;
                        if (waiting && Elapsed >= nextScan)
                        {
                            long sampledAt = Elapsed;
                            Rectangle hit = FindMark(b,cast.Area,signal);
                            if (Finished()) break;
                            if (Check() != b) { sequence.ResetMark(); continue; }
                            if (scans++ != 0) longestGap = Math.Max(longestGap,sampledAt-lastScan);
                            lastScan = sampledAt;
                            if (!hit.IsEmpty) ++sightings;
                            nextScan = sampledAt + 21;
                            if (sequence.Observe(hit, sampledAt))
                            {
                                if (!ClearToRespond(outcomes,b)) continue;
                                string problem = TryPress(last, true, Elapsed + 450,frame);
                                if (problem != null && !Finished())
                                    throw new InvalidOperationException("같은 위치에서 다시 입력할 수 없습니다. " + problem);
                                continue;
                            }
                            // Keep scanning for a late bite while the last OCR sample
                            // finishes. Recast through the usual point and stop checks.
                            if (centerSignal && sampledAt >= sequence.ResultDeadline &&
                                sequence.Candidate.IsEmpty)
                            {
                                if (outcomes != null && outcomes.CheckedThrough < sequence.ResultDeadline &&
                                    sampledAt < sequence.ResultDeadline + 475)
                                    outcomes.Sample(b,sequence.CastId,Elapsed,true);
                                else if (sequence.ExpireCast(Elapsed))
                                {
                                    LogScanSummary();
                                    Log("20초 동안 결과 미확인  ·  다음 위치 선택");
                                    state = "결과 미확인 · 다시 던지기";
                                    continue;
                                }
                            }
                            if (!hit.IsEmpty && sequence.Candidate.IsEmpty && !ignored)
                            {
                                ignored = true;
                                Log("기존 표시 또는 던진 직후의 표시 무시  ·  " + AreaLabel(hit));
                            }
                        }
                        if (outcomes != null) outcomes.Sample(b,sequence.CastId,Elapsed);
                        if (!waiting && sampler != null) RefreshIfNeeded(b,frame,false);
                        if (!waiting) Thread.Sleep(12);
                        else if (Elapsed < nextScan) Thread.Sleep((int)Math.Max(1,Math.Min(8,nextScan-Elapsed)));
                    }
                    normal = !cancelled;
                }
                catch (OperationCanceledException) { if (!cancelled) throw; }
                finally
                {
                    clock.Stop();
                    LogScanSummary();
                    if (Totals != null && (report == null || FishingStarted)) MeasureEnd(frame,normal);
                    else StopMeters();
                    if (outcomes != null)
                        Log(string.Format("결과 문구 검사 {0}회  ·  글자 후보가 있던 화면 {1}회  ·  최장 판독 대기 {2}ms",
                            outcomes.Checks,outcomes.WithLabels,outcomes.SlowestMs));
                }
            }
        }
    }
}
