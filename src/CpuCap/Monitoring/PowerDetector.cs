using System;
using System.Collections.Generic;

namespace CpuCap.Monitoring
{
    /// <summary>The result of a check over an interval (a minute by default).</summary>
    internal sealed class PowerVerdict
    {
        public DateTime Time = DateTime.Now;
        public int Samples;
        public double Seconds;
        public bool OnBattery;
        /// <summary>The Windows power mode at the time of the check (null — unknown).</summary>
        public string Mode;

        // ----- CPU
        public string CpuName;
        /// <summary>CPU power draw data is available.</summary>
        public bool CpuKnown;
        /// <summary>Nominal power, W (0 — unknown).</summary>
        public double CpuNominal;
        public double CpuWatts = -1;
        public double CpuLoad;
        public double CpuMhz;
        public bool CpuLimited;
        /// <summary>The estimated active limit: the power draw while the CPU was hitting its power limit.</summary>
        public double CpuLimitWatts = -1;
        public double CpuLimitMhz;
        public double CpuShare;
        /// <summary>
        /// The CPU was under load long enough for its limit to show
        /// (~10 seconds is enough — less than a notification needs).
        /// </summary>
        public bool CpuMeasured;
        /// <summary>Under load the CPU hit a capped limit at least half of the time.</summary>
        public bool CpuMeasuredCapped;
        /// <summary>Average power draw and clock under load.</summary>
        public double CpuLoadedWatts = -1;
        public double CpuLoadedMhz;

        // ----- GPU (NVIDIA)
        public bool GpuPresent;
        public string GpuName;
        /// <summary>The interval has NVIDIA driver readings.</summary>
        public bool GpuKnown;
        public double GpuNominal;
        public double GpuDefault;
        public double GpuMax;
        /// <summary>The enforced power limit, W (the exact value from the driver).</summary>
        public double GpuLimitWatts = -1;
        public double GpuWatts = -1;
        public double GpuLoad = -1;
        public bool GpuLimited;
        /// <summary>The GPU hit its power limit (the driver lowered the clocks).</summary>
        public bool GpuHitCap;
        public double GpuShare;

        public bool AnyLimited => CpuLimited || GpuLimited;
        public double CpuCut => CpuNominal - CpuLimitWatts;
        public double GpuCut => GpuNominal - GpuLimitWatts;

        public PowerVerdict Clone() => (PowerVerdict)MemberwiseClone();
    }

    /// <summary>
    /// Decides whether power is capped.
    ///  • GPU: the driver's enforced limit is below nominal (for laptops the nominal is the maximum limit
    ///    with Dynamic Boost, for desktops the default one), and the GPU is working at the time.
    ///  • CPU: the exact limit can't be read without a kernel-level driver, so it's estimated from behavior:
    ///    under load the CPU draws all the power it's allowed, and if that's well below nominal
    ///    (and the clock is below the maximum boost), the limit is capped to roughly that value.
    /// For a notification the cap must last a noticeable share of the interval (<see cref="Settings.SustainPercent"/>);
    /// to measure the CPU limit (<see cref="CpuMeasurement"/>) ~10 seconds of load is enough.
    /// </summary>
    internal sealed class PowerDetector
    {
        private readonly List<PowerSample> _samples = new List<PowerSample>(64);
        private double _maxPerf;

        public int Count => _samples.Count;

        /// <summary>The highest clock (in % of base) seen since startup — the "boost ceiling".</summary>
        public double MaxPerf => _maxPerf;

        public void Add(PowerSample sample)
        {
            _samples.Add(sample);
            if (sample.CpuLoad >= 3 && sample.CpuPerf > _maxPerf && sample.CpuPerf < 400)
                _maxPerf = sample.CpuPerf;
        }

        public void Clear() => _samples.Clear();

        public static double CpuNominal(Settings cfg) => cfg.CpuNominalWatts > 0 ? cfg.CpuNominalWatts : CpuInfo.AutoTdp;

        public static double GpuNominal(Settings cfg, Nvml.Device gpu)
        {
            if (cfg.GpuNominalWatts > 0) return cfg.GpuNominalWatts;
            if (gpu == null) return 0;
            if (gpu.Laptop && gpu.MaxWatts > 0) return gpu.MaxWatts;
            return gpu.DefaultWatts > 0 ? gpu.DefaultWatts : gpu.MaxWatts;
        }

        public bool IsCpuCapped(in PowerSample s, Settings cfg, double nominal)
        {
            if (nominal <= 0 || s.CpuWatts < 0 || nominal - s.CpuWatts < cfg.MinLimitWatts)
                return false;
            // Running at maximum boost — it simply doesn't need all the power.
            if (_maxPerf > 105 && s.CpuPerf >= 0.95 * _maxPerf)
                return false;
            // Under full load the CPU would take all the power it's allowed.
            if (s.CpuLoad >= cfg.CpuLoadPercent)
                return true;
            // Under noticeable load it runs below the base clock — it's being held back.
            return s.CpuLoad >= 40 && s.CpuPerf > 0 && s.CpuPerf < 95;
        }

        public static bool IsGpuCapped(in PowerSample s, Settings cfg, double nominal)
        {
            if (!s.GpuRead || nominal <= 0 || s.GpuLimit <= 0 || nominal - s.GpuLimit < cfg.MinLimitWatts)
                return false;
            // A capped limit matters only while the GPU is working.
            return s.GpuLoad >= 0 ? s.GpuLoad >= cfg.GpuLoadPercent : s.GpuWatts >= 0.3 * s.GpuLimit;
        }

        /// <param name="expectedSamples">How many samples a full interval has (0 — don't check completeness).</param>
        public PowerVerdict Evaluate(Settings cfg, Nvml.Device gpu, int expectedSamples, double seconds)
        {
            int n = _samples.Count;
            var v = new PowerVerdict
            {
                Samples = n,
                Seconds = seconds,
                CpuName = CpuInfo.Name,
                CpuNominal = CpuNominal(cfg),
                GpuPresent = gpu != null,
                GpuName = gpu?.Name,
                GpuDefault = gpu?.DefaultWatts ?? 0,
                GpuMax = gpu?.MaxWatts ?? 0,
                GpuNominal = GpuNominal(cfg, gpu),
                OnBattery = PowerContext.OnBattery,
                Mode = PowerContext.ModeName(),
            };
            if (n == 0)
                return v;

            double loadSum = 0, mhzSum = 0, wattsSum = 0;
            int mhzN = 0, wattsN = 0;
            double cpuCapWatts = 0, cpuCapMhz = 0;
            int cpuCapN = 0, cpuCapMhzN = 0;
            double loadedWatts = 0, loadedMhz = 0;
            int loadedN = 0, loadedMhzN = 0;
            double gpuLimitSum = 0, gpuWattsSum = 0, gpuLoadSum = 0, gpuCapLimit = 0;
            int gpuReadN = 0, gpuWattsN = 0, gpuLoadN = 0, gpuCapN = 0, batteryN = 0;

            foreach (var s in _samples)
            {
                loadSum += s.CpuLoad;
                if (s.CpuMhz > 0) { mhzSum += s.CpuMhz; mhzN++; }
                if (s.CpuWatts >= 0) { wattsSum += s.CpuWatts; wattsN++; }
                if (s.OnBattery) batteryN++;
                bool capped = IsCpuCapped(s, cfg, v.CpuNominal);
                if (capped)
                {
                    cpuCapN++;
                    cpuCapWatts += s.CpuWatts;
                    if (s.CpuMhz > 0) { cpuCapMhz += s.CpuMhz; cpuCapMhzN++; }
                }
                // Such samples show the limit: the CPU hits it, is fully loaded,
                // or draws at least its nominal power (so the limit isn't capped).
                if (s.CpuWatts >= 0 && (capped || s.CpuLoad >= cfg.CpuLoadPercent
                                        || (v.CpuNominal > 0 && v.CpuNominal - s.CpuWatts < cfg.MinLimitWatts)))
                {
                    loadedN++;
                    loadedWatts += s.CpuWatts;
                    if (s.CpuMhz > 0) { loadedMhz += s.CpuMhz; loadedMhzN++; }
                }

                if (s.GpuLoad >= 0) { gpuLoadSum += s.GpuLoad; gpuLoadN++; }
                if (s.GpuRead)
                {
                    gpuReadN++;
                    gpuLimitSum += s.GpuLimit;
                    if (s.GpuWatts >= 0) { gpuWattsSum += s.GpuWatts; gpuWattsN++; }
                    if (IsGpuCapped(s, cfg, v.GpuNominal))
                    {
                        gpuCapN++;
                        gpuCapLimit += s.GpuLimit;
                        // The driver sets the "SW power cap" flag even at low power draw, so
                        // "hitting the limit" means the draw is really right at the limit.
                        if ((s.GpuReasons & Nvml.ReasonSwPowerCap) != 0 && s.GpuWatts >= 0.85 * s.GpuLimit)
                            v.GpuHitCap = true;
                    }
                }
            }

            v.CpuLoad = loadSum / n;
            v.CpuMhz = mhzN > 0 ? mhzSum / mhzN : 0;
            v.CpuKnown = wattsN > 0;
            v.CpuWatts = wattsN > 0 ? wattsSum / wattsN : -1;
            v.OnBattery = batteryN * 2 > n;

            int minSamples = Math.Max(3, expectedSamples / 2);
            double sustain = cfg.SustainPercent / 100.0;

            v.CpuShare = (double)cpuCapN / n;
            v.CpuLimited = n >= minSamples && v.CpuShare >= sustain;
            if (cpuCapN > 0)
            {
                v.CpuLimitWatts = cpuCapWatts / cpuCapN;
                v.CpuLimitMhz = cpuCapMhzN > 0 ? cpuCapMhz / cpuCapMhzN : 0;
            }

            int minMeasure = Math.Max(3, (int)Math.Ceiling(10.0 / Math.Max(1, cfg.SampleIntervalSeconds)));
            v.CpuMeasured = loadedN >= minMeasure;
            v.CpuMeasuredCapped = v.CpuMeasured && cpuCapN * 2 >= loadedN;
            if (loadedN > 0)
            {
                v.CpuLoadedWatts = loadedWatts / loadedN;
                v.CpuLoadedMhz = loadedMhzN > 0 ? loadedMhz / loadedMhzN : 0;
            }

            v.GpuKnown = gpuReadN > 0;
            v.GpuLoad = gpuLoadN > 0 ? gpuLoadSum / gpuLoadN : -1;
            v.GpuWatts = gpuWattsN > 0 ? gpuWattsSum / gpuWattsN : -1;
            v.GpuShare = (double)gpuCapN / n;
            v.GpuLimited = n >= minSamples && v.GpuShare >= sustain;
            if (gpuCapN > 0)
                v.GpuLimitWatts = gpuCapLimit / gpuCapN;
            else if (gpuReadN > 0)
                v.GpuLimitWatts = gpuLimitSum / gpuReadN;
            return v;
        }
    }

    /// <summary>Lets through at most one notification per quiet period.</summary>
    internal sealed class NotifyGate
    {
        private DateTime _lastUtc = DateTime.MinValue;

        public DateTime? LastUtc => _lastUtc == DateTime.MinValue ? (DateTime?)null : _lastUtc;

        public bool TryPass(DateTime nowUtc, TimeSpan cooldown)
        {
            // If the clock was set back (nowUtc < _lastUtc), don't block notifications forever.
            if (_lastUtc != DateTime.MinValue && nowUtc >= _lastUtc && nowUtc - _lastUtc < cooldown)
                return false;
            _lastUtc = nowUtc;
            return true;
        }
    }
}
