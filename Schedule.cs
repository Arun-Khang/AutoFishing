using System;
using System.Drawing;

namespace PointKey
{
    internal interface IMatcher
    {
        bool TryFind(Bitmap frame, int thresholdPercent, out Rectangle match);
    }

    internal enum Phase { Ready, Waiting, Cooldown, MissionComplete, Retrying, NoResult }

    internal sealed class Schedule
    {
        private readonly int[] order;
        private readonly Random random;
        private readonly int maxCycles;
        private readonly long duration;
        private readonly bool checkLastResult;
        public bool CheckingLastResult
        {
            get { return checkLastResult && Stage == Phase.Cooldown && maxCycles>0 && Cycles>=maxCycles; }
        }
        public long CheckUntil { get; private set; }
        private int index;
        private int previous = -1;
        private long clearSince = -1;
        private long castAt, lastBlank, firstAt, lastSeen;
        public int CastId { get; private set; }
        public const int BiteWindowMs = 1500;
        private const int CooldownMs = 7000;
        public long ResultDeadline { get { return castAt + 20000; } }
        public const int ConfirmationMs = 60;
        private readonly int castGuard;
        public long RespondBefore { get { return lastBlank + BiteWindowMs; } }
        public long FirstSight { get { return firstAt; } }
        private bool armed;
        private Rectangle candidate;
        public Rectangle Candidate { get { return candidate; } }
        public int Total { get; private set; }
        public int Cycles { get; private set; }
        public long ResumeAt { get; private set; }
        public Phase Stage { get; private set; }

        public Schedule(int count, int cycleLimit, long durationMs, Random rng, int castGuardMs = 800, bool checkLastResult = false)
        {
            if (count < 3 || count > 5 || cycleLimit < 0 || durationMs < 0) throw new ArgumentOutOfRangeException();
            random = rng;
            castGuard = castGuardMs;
            this.checkLastResult = checkLastResult;
            maxCycles = cycleLimit;
            duration = durationMs;
            order = new int[count];
            for (int i = 0; i < count; ++i) order[i] = i;
            index = count;
        }

        public bool IsDone(long now)
        {
            return (maxCycles > 0 && Cycles >= maxCycles && !CheckingLastResult) ||
                (duration > 0 && now >= duration);
        }

        public bool CanStart(long now)
        {
            return Stage != Phase.Waiting && !CheckingLastResult && now >= ResumeAt && !IsDone(now);
        }

        // A shuffled round visits every location once. No repeats across rounds.
        public int NextPoint()
        {
            if (index == order.Length)
            {
                for (int i = index - 1; i > 0; --i) Swap(i, random.Next(i + 1));
                if (order[0] == previous) Swap(0, random.Next(1, index));
                index = 0;
            }
            previous = order[index++];
            return previous;
        }

        private void Swap(int a, int b)
        {
            int temp = order[a]; order[a] = order[b]; order[b] = temp;
        }

        public void Record(long keyUpMs, bool response)
        {
            if (response != (Stage == Phase.Waiting) || (response && !confirmed))
                throw new InvalidOperationException("입력 순서를 확인할 수 없어 정지했습니다.");
            ++Total;
            ResetMark();
            if (response)
            {
                ++Cycles;
                Stage = Phase.Cooldown;
                ResumeAt = keyUpMs + CooldownMs;
                // The final key pair is provisional until late failure text is read.
                CheckUntil = keyUpMs + 2000;
            }
            else
            {
                ++CastId;
                castAt = keyUpMs;
                Stage = Phase.Waiting;
            }
        }

        // Only the game runner requests this transition after checking the
        // final frame. An unknown result is neither a catch nor a failure.
        public bool ExpireCast(long now)
        {
            if (Stage != Phase.Waiting || IsDone(now) || now < ResultDeadline ||
                (!candidate.IsEmpty && now < RespondBefore)) return false;
            ResetMark();
            Stage = Phase.NoResult;
            ResumeAt = now;
            return true;
        }

        // The mission notice completes the current cast without a second
        // keystroke. Unlike a provisional catch, its result is already known.
        public bool MissionCompleted(long now)
        {
            if (Stage != Phase.Waiting || IsDone(now)) return false;
            ResetMark();
            ++Cycles;
            Stage = Phase.MissionComplete;
            ResumeAt = now + CooldownMs;
            return true;
        }

        // A failed cast should never be followed by a reaction key. A result
        // arriving during the ordinary cooldown also takes priority over it.
        public bool Failed(long now)
        {
            if ((Stage != Phase.Waiting && Stage != Phase.Cooldown) || IsDone(now)) return false;
            if (Stage == Phase.Cooldown) --Cycles;
            Stage = Phase.Retrying;
            ResetMark();
            ResumeAt = now + 3000;
            return true;
        }

        // A cast rejected for lack of energy is not a completed fishing cycle.
        public void Recovered(long now)
        {
            Stage = Phase.Ready;
            ResumeAt = Math.Max(ResumeAt, now + 950);
            ResetMark();
        }

        // Each cast needs a clear baseline. Only the last half-second of
        // the longer game guard may collect evidence, never press a key.
        private bool confirmed;

        public void ResetMark()
        {
            candidate = Rectangle.Empty;
            firstAt = lastSeen = lastBlank = clearSince = -1;
            confirmed = armed = false;
        }

        internal bool SameMark(Rectangle hit)
        {
            if (hit.IsEmpty || candidate.IsEmpty) return false;
            int h = Math.Min(candidate.Height, hit.Height);
            int w = Math.Min(candidate.Width, hit.Width);
            return Math.Abs(hit.Height - candidate.Height) <= Math.Max(3,h/4)
                && Math.Abs(hit.Width - candidate.Width) <= Math.Max(3,w/4)
                && Math.Abs(hit.X+hit.Width/2 - candidate.X-candidate.Width/2) <= Math.Max(4,Math.Min(12,w/3))
                && Math.Abs(hit.Y+hit.Height/2 - candidate.Y-candidate.Height/2) <= Math.Max(4,Math.Min(10,h/6));
        }

        public bool Observe(Rectangle hit, long sampledAt)
        {
            if (Stage != Phase.Waiting || IsDone(sampledAt)) return false;
            if (hit.IsEmpty)
            {
                if (!candidate.IsEmpty)
                {
                    // A short rendering dropout cannot extend the original deadline.
                    if (sampledAt-lastSeen <= 60) return false;
                    ResetMark();
                }
                lastBlank = sampledAt;
                if (clearSince < 0) clearSince = sampledAt;
                armed = sampledAt - clearSince >= 250;
                return false;
            }
            long age = sampledAt - castAt;
            int collectAfter = castGuard >= 2000 ? castGuard - 500 : castGuard;
            if (!armed || age < collectAfter || sampledAt >= RespondBefore ||
                (!candidate.IsEmpty && !SameMark(hit)))
            {
                ResetMark();
                return false;
            }
            if (candidate.IsEmpty)
            {
                candidate = hit;
                firstAt = sampledAt;
            }
            lastSeen = sampledAt;
            return age >= castGuard;
        }

        // Leave enough time for a short flash to clear. Budget from
        // the preceding clear sample so a stall cannot revive an old marker.
        public bool Confirm(Rectangle hit, long now)
        {
            confirmed = Stage == Phase.Waiting && !IsDone(now) && now < RespondBefore &&
                now >= castAt + castGuard && now - firstAt >= ConfirmationMs &&
                now - Math.Max(firstAt,castAt+castGuard) <= 650 && SameMark(hit);
            // A rejected signal must actually disappear. A subsequent flicker
            // must not inherit the first candidate's armed state.
            if (!confirmed) ResetMark();
            return confirmed;
        }
    }
}
