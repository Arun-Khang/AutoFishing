using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading.Tasks;

namespace PointKey
{
    // The reader only sees private copies. Consume a result on the engine
    // thread, for the same target bounds and cast that produced the sample.
    internal sealed class OutcomeMonitor
    {
        private readonly OutcomeReader reader;
        private Task<FishingOutcome> pending;
        private Rectangle sampleHit;
        private Rectangle bounds;
        private int cast;
        private bool failureHeld, missionVisible, missionGap;
        private int lastMissionCast = -1;
        private long clearSince = -1, due, sampledAt;
        public long CheckedThrough { get; private set; }
        public Rectangle SearchPanel { get; set; }
        public int Checks { get; private set; }
        public int WithLabels { get; private set; }
        public long SlowestMs { get; private set; }
        public bool Pending { get { return pending != null; } }
        public bool InitialPending { get; private set; }
        public Rectangle LastHit { get; private set; }

        public OutcomeMonitor(bool includeMission)
        {
            if (!KoreanOcr.Available)
                throw new InvalidOperationException("결과 문구 감지에는 Windows 한국어 OCR이 필요합니다.");
            reader = new OutcomeReader(includeMission);
            InitialPending = true;
        }

        public FishingOutcome Poll(Target target, Rectangle current, int currentCast, long now)
        {
            if (pending == null || !pending.IsCompleted) return FishingOutcome.None;
            FishingOutcome outcome = pending.GetAwaiter().GetResult();
            Rectangle hit = sampleHit;
            pending = null;
            if (current != bounds || cast != currentCast) { due = now; return FishingOutcome.None; }
            ++Checks;
            if (reader.LabelCount > 0) ++WithLabels;
            SlowestMs = Math.Max(SlowestMs,now-sampledAt);
            InitialPending = false;
            CheckedThrough = sampledAt;
            if (!hit.IsEmpty && !Visible(target,hit)) return FishingOutcome.None;

            // A regular catch can show exactly the same notice as an instant
            // catch. Do not reuse that event, or disarm the entire next cast.
            // A skipped OCR candidate is not evidence that the line cleared.
            if (outcome == FishingOutcome.GreatSuccess)
            {
                bool fresh = !missionVisible;
                missionVisible = true;
                missionGap = false;
                reader.MissionArea = hit;
                failureHeld = false;
                if (!fresh || cast == 0 || lastMissionCast == cast) return FishingOutcome.None;
                lastMissionCast = cast;
                LastHit = hit;
                return outcome;
            }
            if (missionVisible)
            {
                if (reader.MissionLinePresent || !Visible(target,reader.MissionArea))
                    missionGap = false;
                else if (missionGap)
                    missionVisible = missionGap = false;
                else
                {
                    // Check the disappearance promptly instead of requiring
                    // the same long quiet interval used by failure retries.
                    missionGap = true;
                    due = Math.Min(due,sampledAt+50);
                }
            }

            if (outcome != FishingOutcome.Failure)
            {
                if (clearSince < 0) clearSince = now;
                if (now - clearSince >= 350) failureHeld = false;
                return FishingOutcome.None;
            }
            clearSince = -1;
            bool seen = failureHeld;
            failureHeld = true;
            if (seen || cast == 0) return FishingOutcome.None;
            LastHit = hit;
            return outcome;
        }

        private bool Visible(Target target, Rectangle hit)
        {
            for (int i = 1; i <= 5; i += 2)
            {
                Point p = new Point(bounds.X + hit.X + hit.Width*i/6, bounds.Y + hit.Y + hit.Height/2);
                if (!bounds.Contains(p) || !Desktop.BelongsTo(target,p)) return false;
            }
            return true;
        }

        // Both notices share one capture and OCR pass, separate from the bite region.
        public void Sample(Rectangle current, int currentCast, long now, bool force = false)
        {
            if (pending != null || (!force && currentCast == cast && now < due)) return;
            var image = new Bitmap(current.Width,current.Height,PixelFormat.Format32bppRgb);
            try
            {
                Desktop.Capture(current,image);
                bounds = current;
                cast = currentCast;
                sampledAt = now;
                due = now + 140;
                var searchPanel = SearchPanel;
                pending = Task.Run(delegate {
                    using (image) return reader.Find(image,out sampleHit,searchPanel);
                });
            }
            catch { image.Dispose(); throw; }
        }
    }
}
