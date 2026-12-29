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
            EnergyStart = previous = value;
            Recovered = 0;
        }

        // Also count stable increases observed between casts, e.g. passive recovery.
        internal void Observe(int? value)
        {
            if (!value.HasValue || usingPotion) return;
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
            previous = value;
            usingPotion = true;
        }

        internal void AfterUse(int? value)
        {
            if (!usingPotion) return;
            usingPotion = false;
            if (value.HasValue && previous.HasValue && value > previous) Observe(value);
            else { Recovered = null; previous = value; }
        }

        internal void End(int? value)
        {
            if (usingPotion) AfterUse(value);
            else Observe(value);
            EnergyEnd = value;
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
