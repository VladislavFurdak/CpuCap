using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CpuCap.Monitoring
{
    /// <summary>One measurement of CPU and GPU power.</summary>
    internal struct PowerSample
    {
        /// <summary>CPU load, %.</summary>
        public double CpuLoad;

        /// <summary>Clock while running relative to the base clock, % (100 — base clock).</summary>
        public double CpuPerf;

        /// <summary>Effective clock, MHz (0 — no data).</summary>
        public double CpuMhz;

        /// <summary>CPU (socket) power draw, W; −1 — no data.</summary>
        public double CpuWatts;

        /// <summary>NVIDIA GPU load from the Windows counters, %; −1 — no data.</summary>
        public double GpuLoad;

        /// <summary>This sample has NVIDIA driver readings.</summary>
        public bool GpuRead;

        public double GpuWatts;
        public double GpuLimit;
        public ulong GpuReasons;

        public bool OnBattery;
    }

    /// <summary>
    /// Takes readings:
    ///  • CPU — the Windows "Energy Meter" counters (socket/package power, AMD and Intel)
    ///    and "Processor Information" (load and clock);
    ///  • NVIDIA GPU — the driver (NVML): enforced limit, default and maximum limits, power draw.
    ///    The driver is queried only while the GPU is busy (per the "GPU Engine" counters) — otherwise
    ///    constant queries would keep a laptop's discrete GPU from sleeping.
    /// </summary>
    internal sealed class PowerSampler : IDisposable
    {
        // Which "Energy Meter" instance counts as CPU power, in order of priority.
        private static readonly string[] CpuPowerInstances =
        {
            "current socket power",   // AMD: socket power — the STAPM/PPT limits apply to it
            "rapl_package0_pkg",      // AMD/Intel RAPL: the CPU package (Intel: PL1/PL2 limits)
            "apu power",
        };

        private readonly PdhQuery _cpuQuery;
        private readonly PdhCounter _cpuTime, _cpuPerf, _cpuBase, _energy;
        private readonly PdhQuery _gpuQuery;
        private readonly PdhCounter _gpuEngines;
        private readonly Nvml _nvml;
        private readonly HashSet<string> _nvidiaLuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<PdhItem> _items = new List<PdhItem>(1024);
        private readonly Dictionary<string, string> _engineOfInstance = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _engineSums = new Dictionary<string, double>(StringComparer.Ordinal);
        private string _energyInstance;

        public PowerSampler()
        {
            _cpuQuery = new PdhQuery();
            _cpuTime = _cpuQuery.AddCounter(@"\Processor Information(_Total)\% Processor Time");
            if (_cpuTime == null)
            {
                uint error = _cpuQuery.LastError;
                _cpuQuery.Dispose();
                throw new InvalidOperationException($"CPU counters are unavailable (0x{error:X8})");
            }
            _cpuPerf = _cpuQuery.AddCounter(@"\Processor Information(_Total)\% Processor Performance");
            _cpuBase = _cpuQuery.AddCounter(@"\Processor Information(_Total)\Processor Frequency");
            _energy = _cpuQuery.AddCounter(@"\Energy Meter(*)\Power");
            if (_energy == null)
                Log.Info("The \"Energy Meter\" counters are unavailable — CPU power draw is unknown");

            Adapters = GpuAdapters.Enumerate();
            foreach (var kv in Adapters)
            {
                if (kv.Value.VendorId == GpuAdapters.VendorNvidia)
                    _nvidiaLuids.Add(kv.Key);
            }

            _nvml = Nvml.TryOpen();
            if (_nvml != null && _nvml.Devices.Count == 0)
            {
                _nvml.Dispose();
                _nvml = null;
            }
            if (_nvml != null && _nvidiaLuids.Count > 0)
            {
                try
                {
                    _gpuQuery = new PdhQuery();
                    _gpuEngines = _gpuQuery.AddCounter(@"\GPU Engine(*)\Utilization Percentage");
                }
                catch (Exception ex)
                {
                    Log.Error("The \"GPU Engine\" counters are unavailable", ex);
                }
                if (_gpuEngines == null)
                {
                    _gpuQuery?.Dispose();
                    _gpuQuery = null;
                }
            }
        }

        public IReadOnlyDictionary<string, GpuAdapters.Info> Adapters { get; }

        /// <summary>The NVIDIA GPU, if any.</summary>
        public Nvml.Device Gpu => _nvml?.Devices[0];

        public bool CpuPowerAvailable => _energy != null;

        /// <summary>Which counter is used for CPU power (diagnostics).</summary>
        public string EnergyInstance => _energyInstance;

        public double LastDurationMs { get; private set; }

        /// <summary>The first collection: rate counters compute the difference between two readings.</summary>
        public void Prime()
        {
            _cpuQuery.Collect();
            _gpuQuery?.Collect();
        }

        /// <param name="forceGpu">Query the NVIDIA driver even if the GPU isn't busy.</param>
        public PowerSample Take(bool forceGpu)
        {
            long start = Stopwatch.GetTimestamp();
            var s = new PowerSample { CpuWatts = -1, GpuLoad = -1, GpuWatts = -1, GpuLimit = -1 };

            if (_cpuQuery.Collect() == 0)
            {
                if (_cpuTime.ReadValue(out double load))
                    s.CpuLoad = Math.Clamp(load, 0, 100);
                if (_cpuPerf != null && _cpuPerf.ReadValue(out double perf))
                    s.CpuPerf = perf;
                if (_cpuBase != null && _cpuBase.ReadValue(out double baseMhz) && s.CpuPerf > 0)
                    s.CpuMhz = baseMhz * s.CpuPerf / 100.0;
                if (_energy != null && _energy.ReadArray(_items))
                    s.CpuWatts = PickCpuWatts();
            }
            s.OnBattery = PowerContext.OnBattery;

            var gpu = Gpu;
            if (gpu != null)
            {
                if (_gpuQuery != null)
                    s.GpuLoad = ReadNvidiaLoad();
                bool busy = s.GpuLoad < 0 || s.GpuLoad >= 1;
                if ((busy || forceGpu) && _nvml.Read(gpu, out var reading))
                {
                    s.GpuRead = true;
                    s.GpuWatts = reading.Watts;
                    s.GpuLimit = reading.LimitWatts;
                    s.GpuReasons = reading.Reasons;
                }
            }

            LastDurationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return s;
        }

        private double PickCpuWatts()
        {
            if (_energyInstance != null)
            {
                foreach (var item in _items)
                {
                    if (string.Equals(item.Name, _energyInstance, StringComparison.OrdinalIgnoreCase))
                        return item.Value / 1000.0; // mW → W
                }
            }
            foreach (string wanted in CpuPowerInstances)
            {
                foreach (var item in _items)
                {
                    if (string.Equals(item.Name, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        _energyInstance = item.Name;
                        return item.Value / 1000.0;
                    }
                }
            }
            foreach (var item in _items)
            {
                string name = item.Name.ToLowerInvariant();
                if (name.Contains("pkg") || name.Contains("package") || name.Contains("socket"))
                {
                    _energyInstance = item.Name;
                    return item.Value / 1000.0;
                }
            }
            return -1;
        }

        /// <summary>
        /// NVIDIA GPU load the way Task Manager shows it: the maximum over its engines (3D, Copy, Compute…)
        /// of the sum over all processes. An instance looks like
        /// "pid_1234_luid_0x00000000_0x0001371B_phys_0_eng_0_engtype_3D".
        /// </summary>
        private double ReadNvidiaLoad()
        {
            uint status = _gpuQuery.Collect();
            if (status != 0 && status != PdhQuery.PDH_NO_DATA)
                return -1;
            if (!_gpuEngines.ReadArray(_items))
                return status == PdhQuery.PDH_NO_DATA ? 0 : -1;

            _engineSums.Clear();
            foreach (var item in _items)
            {
                string engine = EngineKey(item.Name);
                if (engine == null)
                    continue;
                _engineSums[engine] = (_engineSums.TryGetValue(engine, out double sum) ? sum : 0) + item.Value;
            }

            double best = 0;
            foreach (double sum in _engineSums.Values)
                best = Math.Max(best, sum);

            if (_engineOfInstance.Count > Math.Max(8192, _items.Count * 4))
                _engineOfInstance.Clear(); // processes come and go — keep the cache from growing forever
            return Math.Clamp(best, 0, 100);
        }

        /// <summary>The engine key of the NVIDIA GPU, or null for other GPUs.</summary>
        private string EngineKey(string instance)
        {
            if (_engineOfInstance.TryGetValue(instance, out string cached))
                return cached;

            string result = null;
            int luid = instance.IndexOf("_luid_", StringComparison.Ordinal);
            int phys = luid < 0 ? -1 : instance.IndexOf("_phys_", luid, StringComparison.Ordinal);
            int engType = phys < 0 ? -1 : instance.IndexOf("_engtype_", phys, StringComparison.Ordinal);
            if (engType > 0)
            {
                int start = luid + "_luid_".Length;
                if (_nvidiaLuids.Contains(instance.Substring(start, phys - start)))
                    result = instance.Substring(start, engType - start);
            }
            _engineOfInstance[instance] = result;
            return result;
        }

        public void Dispose()
        {
            _cpuQuery.Dispose();
            _gpuQuery?.Dispose();
            _nvml?.Dispose();
        }
    }
}
