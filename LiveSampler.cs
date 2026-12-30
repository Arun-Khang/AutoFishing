using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;

namespace PointKey
{
    // One reader per run. No input, overlay work, or access to mutable fishing
    // state on this thread. Only the engine consumes confirmed observations.
    internal sealed class LiveSampler : IDisposable
    {
        private readonly Target target;
        private readonly Size size;
        private readonly object sync = new object();
        private readonly Queue<Reading> queue = new Queue<Reading>();
        private readonly bool energyEnabled, crystalEnabled;
        private Thread worker;
        private volatile bool stopped, paused, idle;
        private volatile int epoch;
        private Rectangle digits, field;
        private int? energyValue, crystalValue;
        private volatile bool energyStale, crystalStale;
        internal bool EnergyStale { get { return energyStale; } }
        internal bool CrystalsStale { get { return crystalStale; } }
        internal Rectangle Field { get { lock(sync) return field; } }

        private struct Reading
        {
            internal bool Energy;
            internal int Value;
        }

        internal LiveSampler(Target target, Size size, Rectangle energyArea, Rectangle field,
            int? initialEnergy, int? initialCrystals)
        {
            this.target = target;
            this.size = size;
            digits = energyArea;
            this.field = field;
            energyValue = initialEnergy;
            crystalValue = initialCrystals;
            energyEnabled = initialEnergy.HasValue;
            crystalEnabled = initialCrystals.HasValue && !field.IsEmpty;
            energyStale = energyEnabled && digits.IsEmpty;
        }

        internal void Start()
        {
            lock(sync)
            {
                if (worker != null || stopped || (!energyEnabled && !crystalEnabled)) return;
                worker = new Thread(Run) { Name = "Fishing HUD", IsBackground = true };
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
        }

        internal void SetIdle(bool value) { idle = value; }

        internal void Pause()
        {
            lock(sync)
            {
                paused = true;
                ++epoch;
                queue.Clear();
                energyStale = energyEnabled;
                crystalStale = crystalEnabled;
                Monitor.PulseAll(sync);
            }
        }

        internal void Resume(int? energy, Rectangle energyArea)
        {
            lock(sync)
            {
                if (stopped) return;
                if (!energyArea.IsEmpty) digits = energyArea;
                energyValue = energy;
                energyStale = energyEnabled && (!energy.HasValue || digits.IsEmpty);
                ++epoch;
                queue.Clear();
                paused = false;
                Monitor.PulseAll(sync);
            }
        }

        internal void Drain(Action<int> onEnergy, Action<int> onCrystal)
        {
            while (true)
            {
                Reading item;
                lock(sync)
                {
                    if (stopped || paused || queue.Count == 0) return;
                    item = queue.Dequeue();
                }
                if (item.Energy) onEnergy(item.Value);
                else onCrystal(item.Value);
            }
        }

        public void Dispose()
        {
            Thread thread;
            lock(sync)
            {
                if (stopped) return;
                stopped = true;
                ++epoch;
                queue.Clear();
                thread = worker;
                Monitor.PulseAll(sync);
            }
            // A slow Windows OCR request may finish later, but it cannot
            // publish or take another screenshot after the run is stopped.
            if (thread != null && thread != Thread.CurrentThread) thread.Join(180);
        }

        private bool Active(int version)
        {
            return !stopped && !paused && epoch == version;
        }

        private bool Current(int version, Rectangle window)
        {
            return Active(version) && Desktop.IsActive(target) && Desktop.Bounds(target) == window;
        }

        private void Publish(int version, Probe p, int? value)
        {
            lock(sync)
            {
                if (!Active(version)) return;
                if (p.Energy) energyStale = !value.HasValue;
                else crystalStale = !value.HasValue;
                if (!value.HasValue) return;
                int? last = p.Energy ? energyValue : crystalValue;
                if (p.Energy) { energyValue = value; digits = p.Anchor; }
                else { crystalValue = value; field = p.Anchor; }
                if (last == value) return;
                if (queue.Count == 32) queue.Dequeue();
                queue.Enqueue(new Reading { Energy = p.Energy, Value = value.Value });
            }
        }

        // Reuse the small capture surfaces and threshold masks. A digit change
        // must persist for two frames before it can affect energy accounting.
        private sealed class Probe : IDisposable
        {
            internal readonly bool Energy;
            internal Rectangle Anchor;
            internal Bitmap Frame;
            internal long Next, Refresh;
            internal int? Candidate;
            internal int Misses;
            private byte[] current, previous, accepted;
            private bool hasPrevious, hasAccepted;

            internal Probe(bool energy) { Energy = energy; }
            public void Dispose() { if (Frame != null) Frame.Dispose(); }

            internal void Reset(Rectangle anchor, long now)
            {
                Anchor = anchor;
                Candidate = null;
                Misses = 0;
                hasAccepted = hasPrevious = false;
                Next = Refresh = now;
            }

            internal Rectangle Surface(Size size)
            {
                double s = Anchor.Width / (Energy ? 115.0 : 132.0);
                Rectangle area = Energy ? Rectangle.Inflate(Anchor,(int)Math.Round(62*s),(int)Math.Round(26*s)) :
                    new Rectangle(Anchor.X-(int)(12*s),Anchor.Y-(int)(26*s),(int)Math.Ceiling(624*s),(int)Math.Ceiling(207*s));
                area.Intersect(new Rectangle(Point.Empty,size));
                if (area.Width < 1 || area.Height < 1 || !area.Contains(Anchor)) return Rectangle.Empty;
                if (Frame == null || Frame.Size != area.Size)
                {
                    Dispose();
                    Frame = new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
                    hasAccepted = hasPrevious = false;
                }
                return area;
            }

            internal unsafe bool NeedsRead(Rectangle local, long now)
            {
                Rectangle region = local;
                if (!Energy)
                {
                    double scale = local.Width / 132.0;
                    region = new Rectangle(local.X,local.Y,(int)(250*scale),(int)(171*scale));
                    region.Intersect(new Rectangle(Point.Empty,Frame.Size));
                }
                int n = region.Width*region.Height;
                if (current == null || current.Length != n)
                {
                    current = new byte[n];
                    previous = new byte[n];
                    accepted = new byte[n];
                    hasAccepted = hasPrevious = false;
                }
                BitmapData data = Frame.LockBits(region,ImageLockMode.ReadOnly,Frame.PixelFormat);
                // Tiny antialiased digits can have almost no pure white
                // pixels. Keep a midtone band as well as the bright strokes.
                bool compact = local.Width < (Energy ? 92 : 106);
                int changed = 0, delta = 0;
                try
                {
                    int i=0;
                    for (int y=0; y<region.Height; y++)
                    {
                        byte* px = (byte*)data.Scan0 + y*data.Stride;
                        for (int x=0; x<region.Width; x++,px+=4,i++)
                        {
                            int white = Math.Min((int)px[0], Math.Min((int)px[1],(int)px[2]));
                            byte ink = (byte)(white>=160 ? 1 : !Energy && px[0]-px[2]>115 ? 2 :
                                compact && white>=100 ? 3 : 0);
                            current[i]=ink;
                            if (previous[i]!=ink) delta++;
                            if (accepted[i]!=ink) changed++;
                        }
                    }
                }
                finally { Frame.UnlockBits(data); }
                int tolerance = Math.Max(1,local.Width*local.Height/245);
                bool stable = hasPrevious && delta <= tolerance;
                Buffer.BlockCopy(current,0,previous,0,n);
                hasPrevious = true;
                if (Energy && !stable) { Candidate = null; return false; }
                return Candidate.HasValue || !hasAccepted || changed > tolerance || now >= Refresh;
            }

            internal void Accept(long now)
            {
                Buffer.BlockCopy(current,0,accepted,0,current.Length);
                hasAccepted = true;
                Refresh = now+5000;
                Misses = 0;
                Candidate = null;
            }
        }

        private bool Visible(Rectangle window, Rectangle anchor, bool energy)
        {
            if (anchor.IsEmpty || !new Rectangle(Point.Empty,size).Contains(anchor)) return false;
            for (int i=1;i<=5;i+=2)
            {
                Point point = new Point(window.X+anchor.X+anchor.Width*i/6,window.Y+anchor.Y+anchor.Height/2);
                if (!Desktop.BelongsTo(target,point)) return false;
            }
            if (!energy)
            {
                for (int row=0;row<2;row++)
                {
                    var p = new Point(window.X+anchor.X+anchor.Width,window.Y+anchor.Y+(85+row*70)*anchor.Width/132);
                    if (window.Contains(p) && !Desktop.BelongsTo(target,p)) return false;
                }
            }
            return true;
        }

        private void Miss(Probe p, int version, long now)
        {
            ++p.Misses;
            p.Candidate = null;
            p.Refresh = now;
            p.Next = now + (p.Energy ? 250 : 500);
            Publish(version,p,null);
        }

        private void Sample(Probe p, int version, Rectangle window, long now, EnergyReader energy, CrystalReader crystals)
        {
            p.Next = now + (p.Energy ? 50 : 500);
            if (p.Anchor.IsEmpty || !Visible(window,p.Anchor,p.Energy))
            {
                Miss(p,version,now);
                return;
            }
            Rectangle area = p.Surface(size);
            if (area.IsEmpty || !Current(version,window)) { Miss(p,version,now); return; }
            Rectangle source = area;
            source.Offset(window.Location);
            Desktop.Capture(source,p.Frame);
            Rectangle local = p.Anchor;
            local.Offset(-area.X,-area.Y);
            if (!Current(version,window)) { Miss(p,version,now); return; }
            if (!p.NeedsRead(local,now))
            {
                if (now>p.Refresh+1000) Miss(p,version,now);
                return;
            }
            int? value = p.Energy ? energy.Read(p.Frame) : crystals.ReadCount(p.Frame,local);
            if (!value.HasValue || !Current(version,window) || !Visible(window,p.Anchor,p.Energy))
            {
                Miss(p,version,now);
                return;
            }
            // Two stable pixel masks are not two independent OCR readings.
            // Confirm changed energy on a separate capture, just like a count.
            if ((!p.Energy || value != energyValue) && value != p.Candidate)
            {
                p.Candidate = value;
                p.Next = now+(p.Energy ? 65 : 150);
                return;
            }
            p.Accept(now);
            Publish(version,p,value);
        }

        private void Run()
        {
            try
            {
                using (var a = new Probe(true))
                using (var b = new Probe(false))
                using (var energy = energyEnabled ? new EnergyReader() : null)
                using (var crystals = crystalEnabled ? new CrystalReader() : null)
                {
                    int version = -1;
                    long nextSearch = 0;
                    var time = Stopwatch.StartNew();
                    while (!stopped)
                    {
                        lock(sync)
                        {
                            while (paused && !stopped) Monitor.Wait(sync);
                            if (stopped) return;
                            long tick = time.ElapsedMilliseconds;
                            if (version != epoch)
                            {
                                version = epoch;
                                a.Reset(digits,tick);
                                b.Reset(field,tick);
                            }
                            long due = Math.Min(energyEnabled ? a.Next : long.MaxValue,crystalEnabled ? b.Next : long.MaxValue);
                            if (due > tick) { Monitor.Wait(sync,(int)Math.Min(500,due-tick)); continue; }
                        }
                        long now = time.ElapsedMilliseconds;
                        try
                        {
                            if (!Desktop.IsActive(target)) throw new InvalidOperationException();
                            Rectangle window = Desktop.Bounds(target);
                            if (window.Size != size) throw new InvalidOperationException();
                            if (energyEnabled && now >= a.Next) Sample(a,version,window,now,energy,crystals);
                            if (crystalEnabled && now >= b.Next && Active(version)) Sample(b,version,window,now,energy,crystals);
                            // Reacquire only while idle, sharing a single snapshot
                            // and rate limit if both anchors are missing.
                            bool lostEnergy = energyEnabled && a.Misses >= 3;
                            bool lostCrystal = crystalEnabled && b.Misses >= 3;
                            if (idle && (lostEnergy || lostCrystal) && now>=nextSearch && Current(version,window))
                            {
                                nextSearch = now+5000;
                                using (var full = new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb))
                                {
                                    Desktop.Capture(window,full);
                                    if (!Current(version,window) || !idle) continue;
                                    if (lostEnergy && energy.Read(full).HasValue && Visible(window,energy.LastArea,true))
                                        a.Reset(energy.LastArea,now);
                                    if (lostCrystal && Current(version,window) && idle)
                                    {
                                        Rectangle relocated = crystals.FindEnteredField(full);
                                        if (Visible(window,relocated,false)) b.Reset(relocated,now);
                                    }
                                }
                            }
                        }
                        catch (Exception)
                        {
                            if (energyEnabled) Miss(a,version,now);
                            if (crystalEnabled) Miss(b,version,now);
                        }
                    }
                }
            }
            catch (Exception)
            {
                energyStale = energyEnabled;
                crystalStale = crystalEnabled;
            }
        }
    }
}
