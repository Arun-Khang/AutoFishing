using System;
using System.Drawing;

namespace PointKey
{
    // The overlay reads an immutable snapshot. Neither OCR nor reading the
    // overlay can delay the fishing loop by waiting for UI work.
    internal sealed class MeterValues
    {
        internal readonly int? Energy, Consumed, Gained;
        internal readonly bool EnergyStale, CrystalsStale;
        internal readonly Rectangle Panel;
        internal MeterValues(int? energy,int? consumed,int? gained,bool energyStale,bool crystalsStale,Rectangle panel)
        {
            Energy=energy; Consumed=consumed; Gained=gained;
            EnergyStale=energyStale; CrystalsStale=crystalsStale; Panel=panel;
        }
    }

    internal sealed partial class Engine
    {
        private LiveSampler sampler;
        private Rectangle energyDigits;
        private long nextMeter;
        private volatile MeterValues meters;
        internal MeterValues Meters { get { return meters; } }

        private void StartMeters()
        {
            if (Totals == null) return;
            sampler = new LiveSampler(target,size,energyDigits,crystalField,Totals.EnergyStart,Totals.CrystalsStart);
            sampler.Start();
            UpdateMeters(true);
        }

        private void OnEnergy(int reading)
        {
            bool held = Totals.EnergyHeld;
            Totals.Observe(reading);
            if (Totals.EnergyHeld && !held)
                Log("기운 급변 보류  ·  직전 " + SessionTotals.Number(Totals.Current) +
                    "  ·  판독 " + SessionTotals.Number(reading) + "  ·  소모·회복량에 반영하지 않았습니다.");
        }
        private void OnCrystal(int reading)
        {
            if (lastCrystal != reading)
                Log("생명의 결정  ·  " + SessionTotals.Number(reading) +
                    "개  ·  시작 대비 " + SessionTotals.Number(reading - Totals.CrystalsStart) + "개");
            lastCrystal = reading;
        }

        private void UpdateMeters(bool force = false)
        {
            if (sampler == null || (!force && Elapsed < nextMeter)) return;
            nextMeter = Elapsed + 50;
            sampler.SetIdle(sequence.Stage == Phase.Cooldown || sequence.Stage == Phase.MissionComplete ||
                sequence.Stage == Phase.Retrying);
            sampler.Drain(OnEnergy,OnCrystal);
            var field = sampler.Field;
            if (!field.IsEmpty && field != crystalField)
            {
                crystalField = field;
                CheckPanel();
            }
            var old = meters;
            int? gained = lastCrystal - Totals.CrystalsStart;
            var panel = Panel;
            bool e = sampler.EnergyStale || Totals.EnergyHeld, c = sampler.CrystalsStale;
            if (old==null || old.Energy!=Totals.Current || old.Consumed!=Totals.UsedSoFar ||
                old.Gained!=gained || old.EnergyStale!=e || old.CrystalsStale!=c || old.Panel!=panel)
                meters = new MeterValues(Totals.Current,Totals.UsedSoFar,gained,e,c,panel);
        }

        private void StopMeters()
        {
            if (sampler == null) return;
            sampler.Drain(OnEnergy,OnCrystal);
            if (!sampler.Field.IsEmpty) crystalField = sampler.Field;
            Totals.LastCrystals = lastCrystal;
            sampler.Dispose();
            sampler = null;
            meters = null;
        }
    }
}
