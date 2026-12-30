using System;
using System.Globalization;

namespace PointKey
{
    // Values are scoped to one run. Unknown readings must never turn into zero.
    internal sealed class SessionTotals
    {
        public int? EnergyStart { get; private set; }
        public int? EnergyEnd { get; private set; }
        public int? Recovered { get; private set; }
        public int? CrystalsStart { get; set; }
        public int? CrystalsEnd { get; set; }
        public int? LastCrystals { get; set; }
        internal int? Current { get { return previous; } }
        internal int? UsedSoFar { get { return Used(previous); } }
        private int? previous;
        private bool usingPotion;

        internal void Begin(int? value)
        {
            EnergyHeld = usingPotion = false;
            EnergyStart = previous = value;
            Recovered = 0;
        }

        // A faint leading 1 can turn 12,345 into 2,345. Counting the
        // correction as recovery then permanently adds 10,000 to usage.
        // Compare consecutive readings, never the cumulative session spend.
        internal bool EnergyHeld { get; private set; }
        internal bool AcceptsEnergy(int value)
        {
            const int largeStep = 8000; // Allow for an ordinary cast or regeneration next to a missing digit.
            return usingPotion || !previous.HasValue || Math.Abs((long)value-previous.Value) < largeStep;
        }

        // Also count stable increases observed between casts, e.g. passive recovery.
        internal void Observe(int? value)
        {
            if (!value.HasValue || usingPotion) return;
            EnergyHeld = !AcceptsEnergy(value.Value);
            if (EnergyHeld) return;
            Record(value.Value);
        }

        private void Record(int value)
        {
            if (value > previous)
            {
                long? sum = (long?)Recovered + value - previous;
                Recovered = sum <= int.MaxValue ? (int?)sum : null;
            }
            previous = value;
        }

        internal void BeforeUse(int? value)
        {
            Observe(value);
            previous = EnergyHeld ? null : value;
            usingPotion = true;
        }

        internal void AfterUse(int? value)
        {
            if (!usingPotion) return;
            usingPotion = false;
            EnergyHeld = false;
            // Only a verified use may add a large refill in one step.
            if (value.HasValue && previous.HasValue && value > previous) Record(value.Value);
            else { Recovered = null; previous = value; }
        }

        internal void End(int? value)
        {
            if (usingPotion) AfterUse(value);
            else Observe(value);
            EnergyEnd = EnergyHeld ? null : value;
        }

        private int? Used(int? end)
        {
            long? result = (long?)EnergyStart + Recovered - end;
            return !usingPotion && result >= 0 && result <= int.MaxValue ? (int?)result : null;
        }
        public int? Consumed { get { return Used(EnergyEnd); } }

        public int? Gained { get { return CrystalsEnd - CrystalsStart; } }
        public bool Provisional { get { return !CrystalsEnd.HasValue && LastCrystals.HasValue; } }
        public int? LatestGain { get { return (CrystalsEnd ?? LastCrystals) - CrystalsStart; } }
        internal static string Number(int? value)
        {
            return value.HasValue ? value.Value.ToString("N0",CultureInfo.InvariantCulture) : "확인 불가";
        }

        internal string EnergyLine
        {
            get { return "생명의 기운  ·  시작 " + Number(EnergyStart) + "  ·  회복 " + Number(Recovered) +
                "  ·  종료 " + Number(EnergyEnd) + "  ·  총 소모 " + Number(Consumed); }
        }
        internal string CrystalLine
        {
            get { return "생명의 결정 (귀속 제외)  ·  시작 " + Number(CrystalsStart) + (Provisional ? "  ·  마지막 확인 " : "  ·  종료 ") +
                Number(CrystalsEnd ?? LastCrystals) + "  ·  " + (Provisional ? "확인 시점 변동 " : Gained < 0 ? "순변동 " : "획득 ") + Number(LatestGain); }
        }
    }
}
