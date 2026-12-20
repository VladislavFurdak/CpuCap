using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using CpuCap.Monitoring;
using CpuCap.UI;

namespace CpuCap
{
    /// <summary>
    /// Command-line tool modes:
    ///   --diag [seconds]            power readings every 2 s;
    ///   --power-check               the 10-second check under load, as after "Remove cap" (no driver restart);
    ///   --selftest                  logic checks on synthetic data;
    ///   --demo [cpu|gpu|both|info]  show a sample notification and exit;
    ///   --preview [folder]          save notification and icon images as PNG;
    ///   --screenshots [folder]      save the README screenshots (docs\screenshots by default);
    ///   --export-assets [folder]    generate the .ico and the installer images.
    /// </summary>
    internal static class DevTools
    {
        private static TextWriter _out;

        public static int? TryRun(List<string> args)
        {
            if (args.Count == 0)
                return null;
            string arg = args.Count > 1 ? args[1] : null;
            try
            {
                switch (args[0].ToLowerInvariant())
                {
                    case "--diag":
                        return Diag(int.TryParse(arg, out int seconds) ? seconds : 20);
                    case "--power-check":
                        return PowerCheckCli();
                    case "--selftest":
                        return SelfTest();
                    case "--demo":
                        return Demo((arg ?? "cpu").ToLowerInvariant());
                    case "--preview":
                        return Preview(arg ?? "preview");
                    case "--screenshots":
                        return Screenshots(arg ?? Path.Combine("docs", "screenshots"));
                    case "--export-assets":
                        return ExportAssets(arg ?? "assets");
                    default:
                        return null;
                }
            }
            catch (Exception ex)
            {
                Out("Error: " + ex);
                return 1;
            }
        }

        public static void Out(string line)
        {
            if (_out == null)
            {
                IntPtr handle = Native.GetStdHandle(Native.STD_OUTPUT_HANDLE);
                uint type = handle == IntPtr.Zero || handle == new IntPtr(-1) ? 0 : Native.GetFileType(handle);
                if (type == Native.FILE_TYPE_DISK || type == Native.FILE_TYPE_PIPE)
                {
                    _out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                }
                else
                {
                    Native.AttachConsole(Native.ATTACH_PARENT_PROCESS);
                    _out = Console.Out;
                }
            }
            _out.WriteLine(line);
        }

        private static int Diag(int seconds)
        {
            var cfg = Settings.Load();
            Out($"CPU Cap {Program.Version} — diagnostics: {seconds} s, a reading every 2 s");
            Out($"CPU: {CpuInfo.Name}; nominal {PowerDetector.CpuNominal(cfg):0} W ({(cfg.CpuNominalWatts > 0 ? "from settings" : "auto")})");
            using (var sampler = new PowerSampler())
            {
                foreach (var kv in sampler.Adapters)
                    Out($"  adapter {kv.Key}  {kv.Value.Name}  (vendor 0x{kv.Value.VendorId:X4})");
                var gpu = sampler.Gpu;
                Out(gpu == null
                    ? "NVIDIA: none"
                    : $"NVIDIA: {gpu.Name}; limits: default {gpu.DefaultWatts:0} W, min {gpu.MinWatts:0}, max {gpu.MaxWatts:0}; "
                      + $"laptop: {(gpu.Laptop ? "yes" : "no")}; nominal {PowerDetector.GpuNominal(cfg, gpu):0} W");
                var detector = new PowerDetector();
                var known = new KnownLimits();
                sampler.Prime();
                int count = Math.Max(1, seconds / 2);
                for (int i = 0; i < count; i++)
                {
                    Thread.Sleep(2000);
                    var s = sampler.Take(i == 0);
                    detector.Add(s);
                    if (s.GpuRead)
                        known.RememberGpu(s.GpuLimit);
                    Out(string.Format(CultureInfo.InvariantCulture,
                        "{0:HH:mm:ss}  CPU {1,5:0.0}% {2,5:0} MHz ({3,5:0.0}% of base) {4,6} W [{5}]  |  GPU {6,6}  {7}  |  {8}  {9:0.0} ms",
                        DateTime.Now, s.CpuLoad, s.CpuMhz, s.CpuPerf, s.CpuWatts >= 0 ? s.CpuWatts.ToString("0.0", CultureInfo.InvariantCulture) : "n/a",
                        sampler.EnergyInstance ?? "-",
                        s.GpuLoad >= 0 ? s.GpuLoad.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "n/a",
                        s.GpuRead
                            ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} W, limit {1:0.0} W, reasons 0x{2:X}", s.GpuWatts, s.GpuLimit, s.GpuReasons)
                            : "driver not queried (GPU not busy)",
                        s.OnBattery ? "battery" : "AC", sampler.LastDurationMs));
                }

                // What the Status window would have shown for this period.
                var v = detector.Evaluate(cfg, gpu, 0, count * 2);
                var lim = new LimitSummary
                {
                    Cpu = CpuMeasurement.From(v),
                    CpuAvailable = sampler.CpuPowerAvailable,
                    GpuPresent = gpu != null,
                    GpuNominal = v.GpuNominal,
                    GpuLimit = known.GpuLimit,
                    GpuTime = known.GpuTime,
                    MinCut = cfg.MinLimitWatts,
                };
                var status = Texts.Status(v, lim, false, null);
                Out("Result: " + Texts.Describe(v));
                Out($"Status window: {status.Title}. {status.Message}");
                foreach (var bar in status.Bars)
                    Out($"  {bar.Label}: {bar.ValueText}");
            }
            return 0;
        }

        /// <summary>The same check as after the "Remove cap" button, but without restarting the driver.</summary>
        private static int PowerCheckCli()
        {
            var devices = PowerReset.FindDevices();
            Out(devices.Count == 0
                ? "No driver for \"Remove cap\""
                : "The \"Remove cap\" button will restart: " + string.Join(", ", devices.ConvertAll(d => $"{d.Name} ({d.Id})")));
            Out($"Check: {PowerCheck.Seconds} s of full load…");
            var v = PowerCheck.Measure(Settings.Load());
            Out("Result: " + Texts.Describe(v));
            var result = Texts.ResetResult(CpuMeasurement.From(v));
            Out($"Notification: {result.Title}. {result.Message}");
            return 0;
        }

        private static int SelfTest()
        {
            var cfg = new Settings { CpuNominalWatts = 35, GpuNominalWatts = 45 };
            int failed = 0;

            PowerSample Cpu(double load, double watts, double perf) => new PowerSample
            {
                CpuLoad = load, CpuWatts = watts, CpuPerf = perf, CpuMhz = 32 * perf, GpuLoad = 0, GpuWatts = -1, GpuLimit = -1,
            };
            PowerSample Gpu(double load, double limit, double watts) => new PowerSample
            {
                CpuLoad = 20, CpuWatts = 15, CpuPerf = 120, CpuMhz = 3800,
                GpuLoad = load, GpuRead = true, GpuLimit = limit, GpuWatts = watts, GpuReasons = Nvml.ReasonSwPowerCap,
            };

            void Check(string name, bool cpuExpected, bool gpuExpected, Func<int, PowerSample> make, int count = 30)
            {
                var detector = new PowerDetector();
                for (int i = 0; i < count; i++)
                    detector.Add(make(i));
                var v = detector.Evaluate(cfg, null, 30, count * 2);
                bool ok = v.CpuLimited == cpuExpected && v.GpuLimited == gpuExpected;
                if (!ok)
                    failed++;
                string result = (v.CpuLimited ? $"CPU capped at ~{v.CpuLimitWatts:0.#} W (−{v.CpuCut:0.#}) " : "")
                              + (v.GpuLimited ? $"GPU capped at {v.GpuLimitWatts:0.#} W (−{v.GpuCut:0.#}) " : "");
                Out($"{(ok ? "OK  " : "FAIL")}  {name}: {(result.Length > 0 ? result.Trim() : "not capped")}");
            }

            Check("idle: 10% load, 9 W", false, false, i => Cpu(10, 9, 70));
            Check("full load, but the CPU gets 10 of 35 W", true, false, i => Cpu(100, 10, 52));
            Check("full load at nominal (34 W)", false, false, i => Cpu(100, 34, 120));
            Check("full load above nominal (54 W)", false, false, i => Cpu(100, 54, 130));
            Check("partial load at maximum boost", false, false, i => i < 3 ? Cpu(10, 12, 148) : Cpu(45, 20, 145));
            Check("partial load, but below the base clock", true, false, i => Cpu(50, 10, 55));
            Check("capped only a third of the minute", false, false, i => i < 10 ? Cpu(100, 10, 52) : Cpu(10, 9, 70));
            Check("too little data (5 samples of 30)", false, false, i => Cpu(100, 10, 52), count: 5);
            Check("GPU under load: limit 40 of 45 W", false, true, i => Gpu(90, 40, 40));
            Check("limit 40 of 45 W, but the GPU is almost idle", false, false, i => Gpu(5, 40, 8));
            Check("GPU at its full 45 W limit", false, false, i => Gpu(95, 45, 44));
            Check("capped by 2 W — below the 3 W threshold", false, false, i => Gpu(95, 43, 43));

            // Measuring the CPU limit for the Status window: ~10 seconds of load is enough.
            void CheckMeasure(string name, bool capped, double watts, Func<int, PowerSample> make)
            {
                var detector = new PowerDetector();
                for (int i = 0; i < 30; i++)
                    detector.Add(make(i));
                var m = CpuMeasurement.From(detector.Evaluate(cfg, null, 30, 60));
                bool ok = watts < 0 ? m == null : m != null && m.Capped == capped && Math.Abs(m.Watts - watts) < 0.5;
                if (!ok)
                    failed++;
                string result = m == null ? "no measurement" : m.Capped ? $"capped at ~{m.Watts:0.#} W" : $"not capped, {m.Watts:0.#} W";
                Out($"{(ok ? "OK  " : "FAIL")}  measurement under load — {name}: {result}");
            }

            CheckMeasure("20 s of full load, 10 of 35 W", true, 10, i => i < 10 ? Cpu(100, 10, 52) : Cpu(10, 9, 70));
            CheckMeasure("full load at nominal", false, 34, i => Cpu(100, 34, 120));
            CheckMeasure("20 s at 75% load, 40 W — above nominal", false, 40, i => i < 10 ? Cpu(75, 40, 103) : Cpu(10, 9, 70));
            CheckMeasure("idle", false, -1, i => Cpu(10, 9, 70));
            CheckMeasure("6 s of load — too short", false, -1, i => i < 3 ? Cpu(100, 10, 52) : Cpu(10, 9, 70));
            CheckMeasure("partial load at boost", false, -1, i => i < 3 ? Cpu(10, 12, 148) : Cpu(45, 20, 145));

            PowerVerdict Window(Func<int, PowerSample> make, bool battery)
            {
                var detector = new PowerDetector();
                for (int i = 0; i < 30; i++)
                    detector.Add(make(i));
                var w = detector.Evaluate(cfg, null, 30, 60);
                w.OnBattery = battery;
                w.Mode = "balanced";
                return w;
            }

            var known = new KnownLimits();
            known.Remember(Window(i => Cpu(100, 10, 52), battery: false));
            known.Remember(Window(i => Cpu(10, 9, 70), battery: false));
            bool memoryOk = known.Cpu(false, "balanced")?.Capped == true
                            && known.Cpu(true, "balanced") == null
                            && known.Cpu(false, "best power efficiency") == null;
            if (!memoryOk)
                failed++;
            Out($"{(memoryOk ? "OK  " : "FAIL")}  a measurement is kept per power state, and idle time doesn't erase it");

            var idle = Window(i => Cpu(10, 12, 70), battery: false);
            var lim = new LimitSummary
            {
                Cpu = known.Cpu(false, "balanced"),
                GpuPresent = true,
                GpuNominal = 45,
                GpuLimit = 40,
                GpuTime = DateTime.Now,
                MinCut = cfg.MinLimitWatts,
            };
            var cut = Texts.Status(idle, lim, false, null);
            lim.Cpu = null;
            lim.GpuLimit = 45;
            var unknown = Texts.Status(idle, lim, false, null);
            lim.Measuring = true;
            var measuring = Texts.Status(idle, lim, false, null);
            bool statusOk = cut.Kind == PopupKind.Cpu && cut.Bars.Count == 2
                            && cut.Bars[0].ValueText.StartsWith("~10") && cut.Bars[1].ValueText.StartsWith("40")
                            && unknown.Kind == PopupKind.Info && unknown.Bars[0].Fraction < 0
                            && measuring.Title.StartsWith("Measuring");
            if (!statusOk)
                failed++;
            Out($"{(statusOk ? "OK  " : "FAIL")}  Status window: \"{cut.Title}\" / \"{unknown.Title}\" / \"{measuring.Title}\"");

            // "Remove cap": which driver to restart, from the ACPI device list (AMD PMF can't be restarted without a reboot).
            var ids = PowerReset.SplitMultiString((@"ACPI\PNP0C0A\0" + "\0" + @"ACPI\AMDI0100\0" + "\0" + @"ACPI\NVDA0820\NPCF" + "\0\0" + "junk").ToCharArray());
            var targets = PowerReset.Match(ids);
            bool resetOk = ids.Count == 3 && targets.Count == 1 && targets[0].Id == @"ACPI\NVDA0820\NPCF"
                           && PowerReset.Match(new[] { @"ACPI\PNP0C0A\0" }).Count == 0;
            if (!resetOk)
                failed++;
            Out($"{(resetOk ? "OK  " : "FAIL")}  \"Remove cap\" will restart: {string.Join(", ", targets.ConvertAll(t => t.Name))}");

            var deep = new CpuMeasurement { Capped = true, Watts = 10, Nominal = 35 };
            var helped = Texts.ResetResult(new CpuMeasurement { Capped = false, Watts = 36, Nominal = 35 }, deep);
            var grew = Texts.ResetResult(new CpuMeasurement { Capped = true, Watts = 26, Nominal = 35 }, deep);
            var notHelped = Texts.ResetResult(new CpuMeasurement { Capped = true, Watts = 10, Nominal = 35 }, deep);
            bool resultOk = helped.Kind == PopupKind.Info && grew.Kind == PopupKind.Info && grew.Title.Contains("went up")
                            && notHelped.Kind == PopupKind.Cpu && notHelped.Title.Contains("25")
                            && PowerReset.IsDeepCut(10, 35) && !PowerReset.IsDeepCut(26, 35);
            if (!resultOk)
                failed++;
            Out($"{(resultOk ? "OK  " : "FAIL")}  button result: \"{helped.Title}\" / \"{grew.Title}\" / \"{notHelped.Title}\"");

            var gate = new NotifyGate();
            var t0 = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
            var cooldown = TimeSpan.FromMinutes(15);
            bool[] passes =
            {
                gate.TryPass(t0, cooldown),                  // the first one — show
                gate.TryPass(t0.AddMinutes(5), cooldown),    // 5 min later — no
                gate.TryPass(t0.AddMinutes(14.9), cooldown), // 14.9 min later — no
                gate.TryPass(t0.AddMinutes(15), cooldown),   // 15 min later — yes
                gate.TryPass(t0.AddMinutes(20), cooldown),   // 5 min after that — no
            };
            bool gateOk = passes[0] && !passes[1] && !passes[2] && passes[3] && !passes[4];
            if (!gateOk)
                failed++;
            Out($"{(gateOk ? "OK  " : "FAIL")}  at most once every 15 minutes: {string.Join(", ", passes)}");

            var tdp = new (string Name, double Watts)[]
            {
                ("AMD Ryzen 7 7735HS with Radeon Graphics", 35),
                ("AMD Ryzen 9 7945HX with Radeon Graphics", 55),
                ("AMD Ryzen 7 7840U w/ Radeon 780M Graphics", 28),
                ("13th Gen Intel(R) Core(TM) i7-13700H", 45),
                ("Intel(R) Core(TM) Ultra 7 155H", 28),
                ("12th Gen Intel(R) Core(TM) i5-1235U", 15),
            };
            foreach (var (name, watts) in tdp)
            {
                double guess = CpuInfo.GuessTdp(name);
                bool ok = Math.Abs(guess - watts) < 0.1;
                if (!ok)
                    failed++;
                Out($"{(ok ? "OK  " : "FAIL")}  nominal of \"{name}\": {guess:0} W");
            }

            Out(failed == 0 ? "All checks passed" : $"Checks failed: {failed}");
            return failed == 0 ? 0 : 1;
        }

        private static int Demo(string kind)
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var content = kind == "info" ? Texts.Welcome(new Settings()) : Texts.Demo(kind);
            var popup = new NotificationPopup(content, 8);
            popup.FormClosed += (s, e) => Application.ExitThread();
            popup.ShowPopup();
            Out($"Notification: {popup.Bounds}; screen work area: {Screen.PrimaryScreen?.WorkingArea}");
            Application.Run();
            return 0;
        }

        private static PopupContent WithButton(PopupContent content)
        {
            content.ActionText = Texts.ResetActionText;
            return content;
        }

        private static int Preview(string dir)
        {
            Directory.CreateDirectory(dir);
            var cfg = new Settings();
            var now = new PowerVerdict
            {
                Samples = 20, Seconds = 40, CpuKnown = true, CpuNominal = 35, CpuWatts = 12, CpuLoad = 10, CpuMhz = 2150,
                GpuPresent = true, GpuKnown = true, GpuNominal = 45, GpuLimitWatts = 40, GpuWatts = 2.3, GpuLoad = 3,
            };
            var gpuAsleep = now.Clone();
            gpuAsleep.GpuKnown = false;
            gpuAsleep.GpuWatts = -1;
            var capped = new CpuMeasurement { Time = DateTime.Today.AddHours(13.65), Capped = true, Watts = 10, Mhz = 1400, Nominal = 35 };
            var yesterday = new CpuMeasurement { Time = DateTime.Today.AddHours(-2.9), Capped = true, Watts = 9.6, Mhz = 1400, Nominal = 35 };
            var fine = new CpuMeasurement { Time = DateTime.Today.AddHours(14.04), Capped = false, Watts = 34, Mhz = 3900, Nominal = 35 };
            // While the GPU sleeps, its limit is known only as of the last query.
            LimitSummary Lim(CpuMeasurement m, double gpuLimit, double gpuReadMinutesAgo = 0, bool measuring = false) => new LimitSummary
            {
                Cpu = m, GpuPresent = true, GpuNominal = 45, GpuLimit = gpuLimit,
                GpuTime = DateTime.Now.AddMinutes(-gpuReadMinutesAgo), Measuring = measuring,
            };

            var samples = new List<(string Name, PopupContent Content)>
            {
                ("cpu", Texts.Demo("cpu")),
                ("gpu", Texts.Demo("gpu")),
                ("both", Texts.Demo("both")),
                ("status-cut", Texts.Status(now, Lim(capped, 40), false, null)),
                ("status-yesterday", Texts.Status(now, Lim(yesterday, 45), false, null)),
                ("status-unknown", Texts.Status(gpuAsleep, Lim(null, 40, 37), false, null)),
                ("status-measuring", Texts.Status(now, Lim(null, 40, 0, measuring: true), false, null)),
                ("status-ok", Texts.Status(gpuAsleep, Lim(fine, 45, 1), false, null)),
                ("status-stale", Texts.Status(gpuAsleep, Lim(yesterday, 30, 800), false, null)),
                ("status-button", WithButton(Texts.Status(now, Lim(capped, 40), false, null))),
                ("cpu-button", WithButton(Texts.Demo("cpu"))),
                ("reset-started", Texts.ResetStarted()),
                ("reset-helped", Texts.ResetResult(fine, capped)),
                ("reset-grew", Texts.ResetResult(new CpuMeasurement { Capped = true, Watts = 26, Mhz = 3000, Nominal = 35 }, capped)),
                ("reset-failed", Texts.ResetResult(capped, capped)),
                ("welcome", Texts.Welcome(cfg)),
            };

            foreach (float scale in new[] { 1f, 1.5f })
            {
                foreach (var (name, content) in samples)
                    SaveOnBackground(content, scale, Path.Combine(dir, $"{name}@{scale * 100:0}.png"));
            }

            // Icons in every state on a dark and a light taskbar.
            int[] sizes = { 16, 24, 48 };
            Color[] states = { IconFactory.Teal, IconFactory.Amber, IconFactory.Violet, IconFactory.Gray };
            int cell = 56;
            using (var sheet = new Bitmap(cell * sizes.Length * states.Length + 160, cell * 2 + 20, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(sheet))
                {
                    g.Clear(Color.FromArgb(243, 243, 243));
                    using (var dark = new SolidBrush(Color.FromArgb(32, 32, 32)))
                        g.FillRectangle(dark, 0, 0, sheet.Width, sheet.Height / 2);
                    for (int half = 0; half < 2; half++)
                    {
                        int x = 10;
                        foreach (var state in states)
                        {
                            foreach (int size in sizes)
                            {
                                using (var icon = IconFactory.Render(size, state))
                                    g.DrawImageUnscaled(icon, x + (cell - size) / 2, half * (sheet.Height / 2) + (sheet.Height / 2 - size) / 2);
                                x += cell;
                            }
                        }
                    }
                    using (var big = IconFactory.Render(128, IconFactory.Teal))
                        g.DrawImageUnscaled(big, sheet.Width - 138, (sheet.Height - 128) / 2);
                }
                string file = Path.Combine(dir, "icons.png");
                sheet.Save(file, ImageFormat.Png);
                Out(file);
            }
            return 0;
        }

        /// <summary>
        /// The README screenshots: the real notification and Status window renderer with typical values for a laptop
        /// whose CPU is capped to ~10 of 35 W, on a desktop-like background.
        /// </summary>
        private static int Screenshots(string dir)
        {
            Directory.CreateDirectory(dir);
            DateTime at = DateTime.Today.AddHours(14).AddMinutes(38);

            var cpuCapped = new PowerVerdict
            {
                Time = at, Samples = 30, Seconds = 60, CpuKnown = true, CpuNominal = 35, CpuWatts = 10, CpuLoad = 98,
                CpuLimited = true, CpuLimitWatts = 10, CpuLimitMhz = 1400,
                GpuPresent = true, GpuKnown = true, GpuNominal = 45, GpuLimitWatts = 40, GpuWatts = 3,
            };
            var gpuCapped = new PowerVerdict
            {
                Time = at, Samples = 30, Seconds = 60, CpuKnown = true, CpuNominal = 35, CpuWatts = 21, CpuLoad = 35,
                GpuPresent = true, GpuKnown = true, GpuNominal = 45, GpuLimitWatts = 40, GpuWatts = 39, GpuLoad = 90,
                GpuLimited = true, GpuHitCap = true,
            };
            var now = new PowerVerdict
            {
                Time = at, Samples = 20, Seconds = 40, CpuKnown = true, CpuNominal = 35, CpuWatts = 12, CpuLoad = 10,
                GpuPresent = true, GpuKnown = true, GpuNominal = 45, GpuLimitWatts = 40, GpuWatts = 2.3, GpuLoad = 3,
            };
            var limits = new LimitSummary
            {
                Cpu = new CpuMeasurement { Time = at.AddMinutes(-7), Capped = true, Watts = 10, Mhz = 1400, Nominal = 35 },
                GpuPresent = true, GpuNominal = 45, GpuLimit = 40, GpuTime = DateTime.Now,
            };

            var status = WithButton(Texts.Status(now, limits, false, null));
            status.Time = at;
            var shots = new List<(string Name, PopupContent Content)>
            {
                ("status", status),
                ("notification-cpu", WithButton(Texts.ForVerdict(cpuCapped))),
                ("notification-gpu", Texts.ForVerdict(gpuCapped)),
            };
            foreach (var (name, content) in shots)
                SaveOnBackground(content, 1.5f, Path.Combine(dir, name + ".png"));
            return 0;
        }

        /// <summary>Renders a notification card on a desktop-like gradient and saves it as PNG.</summary>
        private static void SaveOnBackground(PopupContent content, float scale, string file)
        {
            using (var card = PopupRenderer.RenderToBitmap(content, scale))
            using (var canvas = new Bitmap(card.Width + 60, card.Height + 60, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(canvas))
                {
                    var rect = new Rectangle(0, 0, canvas.Width, canvas.Height);
                    using (var bg = new LinearGradientBrush(rect, Color.FromArgb(58, 98, 148), Color.FromArgb(168, 118, 150), 30f))
                        g.FillRectangle(bg, rect);
                    g.DrawImage(card, 30, 30, card.Width, card.Height);
                }
                canvas.Save(file, ImageFormat.Png);
                Out(file);
            }
        }

        private static int ExportAssets(string dir)
        {
            Directory.CreateDirectory(dir);
            string ico = Path.Combine(dir, "cpucap.ico");
            IconFactory.SaveIco(ico, IconFactory.Teal);
            Out(ico);
            foreach (int size in new[] { 55, 83, 110, 138 })
            {
                string file = Path.Combine(dir, $"wizard-small-{size}.png");
                using (var bmp = IconFactory.RenderWizardSmall(size))
                    bmp.Save(file, ImageFormat.Png);
                Out(file);
            }
            foreach (var (w, h) in new[] { (164, 314), (246, 459), (328, 628) })
            {
                string file = Path.Combine(dir, $"wizard-large-{w}.png");
                using (var bmp = IconFactory.RenderWizardLarge(w, h))
                    bmp.Save(file, ImageFormat.Png);
                Out(file);
            }
            return 0;
        }
    }
}
