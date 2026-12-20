using System;
using System.Threading;

namespace CpuCap.Monitoring
{
    /// <summary>
    /// The background monitoring thread: every <see cref="Settings.SampleIntervalSeconds"/> seconds it takes
    /// power readings, and every <see cref="Settings.CheckIntervalSeconds"/> (once a minute by default)
    /// it reaches a verdict. Events are raised on the UI thread.
    /// </summary>
    internal sealed class MonitorService : IDisposable
    {
        private readonly SynchronizationContext _ui;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly PowerDetector _detector = new PowerDetector();
        private readonly object _sync = new object();
        private Thread _thread;
        private volatile Settings _settings;
        private volatile bool _paused;
        private long _windowStart;
        private bool _disposed;

        public MonitorService(SynchronizationContext ui, Settings settings)
        {
            _ui = ui;
            _settings = settings;
        }

        /// <summary>A new measurement (about every 2 seconds).</summary>
        public event Action<PowerSample> SampleTaken;

        /// <summary>The verdict for an interval (once a minute by default).</summary>
        public event Action<PowerVerdict> Evaluated;

        /// <summary>Monitoring couldn't start.</summary>
        public event Action<string> Failed;

        /// <summary>The NVIDIA GPU (null — none, or no driver).</summary>
        public Nvml.Device Gpu { get; private set; }

        public bool CpuPowerAvailable { get; private set; } = true;

        public bool Paused
        {
            get => _paused;
            set
            {
                if (_paused == value) return;
                _paused = value;
                _wake.Set();
            }
        }

        public void UpdateSettings(Settings settings)
        {
            _settings = settings;
            _wake.Set();
        }

        public void Start()
        {
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "CPU Cap monitor",
                Priority = ThreadPriority.BelowNormal,
            };
            _thread.Start();
        }

        /// <summary>Averages since the start of the current interval (for the Status window).</summary>
        public PowerVerdict Snapshot()
        {
            var cfg = _settings;
            lock (_sync)
            {
                double seconds = (Environment.TickCount64 - Interlocked.Read(ref _windowStart)) / 1000.0;
                return _detector.Evaluate(cfg, Gpu, 0, seconds);
            }
        }

        private void Run()
        {
            PowerSampler sampler;
            try
            {
                sampler = new PowerSampler();
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't start monitoring", ex);
                Post(() => Failed?.Invoke(ex.Message));
                return;
            }

            using (sampler)
            {
                Gpu = sampler.Gpu;
                CpuPowerAvailable = sampler.CpuPowerAvailable;
                var cfg0 = _settings;
                Log.Info($"CPU: {CpuInfo.Name}, nominal {PowerDetector.CpuNominal(cfg0):0} W"
                         + (cfg0.CpuNominalWatts > 0 ? " (from settings)" : " (auto)")
                         + (sampler.CpuPowerAvailable ? "" : "; power counters are unavailable"));
                Log.Info(Gpu == null
                    ? "No NVIDIA GPU found — GPU limits aren't tracked"
                    : $"GPU: {Gpu.Name}, limits: default {Gpu.DefaultWatts:0} W, maximum {Gpu.MaxWatts:0} W; "
                      + $"nominal {PowerDetector.GpuNominal(cfg0, Gpu):0} W");

                var waits = new WaitHandle[] { _stop, _wake };
                bool primed = false;
                bool firstGpuRead = true; // read the GPU once right away to know its current limit
                long lastSample = 0;
                while (true)
                {
                    var cfg = _settings;
                    if (_paused)
                    {
                        lock (_sync) _detector.Clear();
                        primed = false;
                        if (WaitHandle.WaitAny(waits) == 0)
                            return;
                        continue;
                    }

                    if (!primed)
                    {
                        sampler.Prime();
                        lastSample = Environment.TickCount64;
                        Interlocked.Exchange(ref _windowStart, lastSample);
                        primed = true;
                    }

                    int signaled = WaitHandle.WaitAny(waits, cfg.SampleIntervalSeconds * 1000);
                    if (signaled == 0)
                        return;
                    if (signaled == 1)
                        continue; // settings changed or monitoring was paused

                    PowerSample sample;
                    try
                    {
                        sample = sampler.Take(firstGpuRead);
                        firstGpuRead = false;
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Error while taking readings", ex);
                        continue;
                    }

                    long now = Environment.TickCount64;
                    long gapMs = now - lastSample;
                    lastSample = now;
                    if (gapMs > Math.Max(3 * cfg.SampleIntervalSeconds, cfg.SampleIntervalSeconds + 5) * 1000L)
                    {
                        // The PC slept or the thread got no CPU time for a long while: such readings are useless.
                        lock (_sync) _detector.Clear();
                        Interlocked.Exchange(ref _windowStart, now);
                        continue;
                    }

                    lock (_sync) _detector.Add(sample);
                    Post(() => SampleTaken?.Invoke(sample));

                    double windowSeconds = (now - Interlocked.Read(ref _windowStart)) / 1000.0;
                    if (windowSeconds >= cfg.CheckIntervalSeconds - 0.5)
                    {
                        PowerVerdict verdict;
                        int expected = (int)Math.Round((double)cfg.CheckIntervalSeconds / cfg.SampleIntervalSeconds);
                        lock (_sync)
                        {
                            verdict = _detector.Evaluate(cfg, Gpu, expected, windowSeconds);
                            _detector.Clear();
                        }
                        Interlocked.Exchange(ref _windowStart, now);
                        Post(() => Evaluated?.Invoke(verdict));
                    }
                }
            }
        }

        private void Post(Action action)
        {
            _ui.Post(_ =>
            {
                try { action(); }
                catch (Exception ex) { Log.Error("Error handling a monitoring event", ex); }
            }, null);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stop.Set();
            _thread?.Join(3000);
        }
    }
}
