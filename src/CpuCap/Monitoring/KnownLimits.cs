using System;
using System.Collections.Generic;

namespace CpuCap.Monitoring
{
    /// <summary>
    /// A measurement of the CPU limit under load. Without a kernel-level driver the limit itself can't be read:
    /// it only shows while the CPU is loaded and draws all the power it's allowed.
    /// </summary>
    internal sealed class CpuMeasurement
    {
        public DateTime Time;
        /// <summary>The CPU hit a limit below nominal.</summary>
        public bool Capped;
        /// <summary>Capped — the estimated limit; not capped — what the CPU drew under load.</summary>
        public double Watts;
        public double Mhz;
        public double Nominal;
        public bool OnBattery;
        public string Mode;

        public double Cut => Nominal - Watts;

        /// <summary>The measurement from an interval's verdict (null — the CPU was hardly under load).</summary>
        public static CpuMeasurement From(PowerVerdict v)
        {
            if (v == null || !v.CpuMeasured)
                return null;
            bool capped = v.CpuMeasuredCapped;
            return new CpuMeasurement
            {
                Time = v.Time,
                Capped = capped,
                Watts = capped ? v.CpuLimitWatts : v.CpuLoadedWatts,
                Mhz = capped ? v.CpuLimitMhz : v.CpuLoadedMhz,
                Nominal = v.CpuNominal,
                OnBattery = v.OnBattery,
                Mode = v.Mode,
            };
        }
    }

    /// <summary>
    /// The last known limits. The CPU measurement is kept separately for each power source and mode:
    /// on battery or in the efficiency mode the limits usually differ from those on AC.
    /// </summary>
    internal sealed class KnownLimits
    {
        private readonly Dictionary<string, CpuMeasurement> _cpu = new Dictionary<string, CpuMeasurement>();

        /// <summary>The last GPU limit from the driver, W (−1 — not read yet).</summary>
        public double GpuLimit { get; private set; } = -1;

        /// <summary>When the GPU limit was last read (while the GPU sleeps, the driver isn't queried).</summary>
        public DateTime GpuTime { get; private set; }

        /// <summary>Remembers the CPU measurement if the CPU was under load during the interval; idle time doesn't erase it.</summary>
        public void Remember(PowerVerdict v)
        {
            var m = CpuMeasurement.From(v);
            if (m != null)
                _cpu[Key(m.OnBattery, m.Mode)] = m;
        }

        public void RememberGpu(double limitWatts)
        {
            if (limitWatts > 0)
            {
                GpuLimit = limitWatts;
                GpuTime = DateTime.Now;
            }
        }

        /// <summary>The last measurement for this power state (null — not measured under load yet).</summary>
        public CpuMeasurement Cpu(bool onBattery, string mode) =>
            _cpu.TryGetValue(Key(onBattery, mode), out var m) ? m : null;

        public void ForgetCpu() => _cpu.Clear();

        private static string Key(bool onBattery, string mode) => (onBattery ? "battery|" : "ac|") + (mode ?? "");
    }

    /// <summary>A summary of the limits for the Status window, the menu, the tooltip and the icon color.</summary>
    internal sealed class LimitSummary
    {
        /// <summary>The last CPU measurement under load (null — none yet).</summary>
        public CpuMeasurement Cpu;
        /// <summary>CPU power counters are available.</summary>
        public bool CpuAvailable = true;
        public bool GpuPresent;
        public double GpuNominal;
        /// <summary>The last GPU limit from the driver, W (−1 — unknown).</summary>
        public double GpuLimit = -1;
        public DateTime GpuTime;
        /// <summary>A limit counts as capped if it's at least this many watts below nominal.</summary>
        public double MinCut = 3;
        /// <summary>A CPU limit check (at startup or after "Remove cap") is running right now.</summary>
        public bool Measuring;

        public bool CpuCut => Cpu != null && Cpu.Capped;
        public bool GpuKnown => GpuPresent && GpuNominal > 0 && GpuLimit > 0;
        /// <summary>
        /// The GPU limit was read a while ago: it changes (for example, when the CPU takes a share of the common
        /// power budget), and while the GPU sleeps the driver isn't queried.
        /// </summary>
        public bool GpuStale => GpuKnown && DateTime.Now - GpuTime > TimeSpan.FromMinutes(2);
        public bool GpuCut => GpuKnown && GpuNominal - GpuLimit >= MinCut;
        public double GpuCutWatts => GpuNominal - GpuLimit;
    }
}
