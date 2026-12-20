using System;
using System.Collections.Generic;
using System.Globalization;
using CpuCap.Monitoring;
using CpuCap.UI;

namespace CpuCap
{
    /// <summary>
    /// Texts of the notifications, the menu, the icon tooltip and the log. Between a number and its unit there is
    /// a narrow no-break space U+202F: with a regular no-break space (U+00A0) GDI+ draws a double space before
    /// the number when it wraps a line.
    /// </summary>
    internal static class Texts
    {
        private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

        /// <summary>The notification about capped power.</summary>
        public static PopupContent ForVerdict(PowerVerdict v)
        {
            bool cpu = v.CpuLimited, gpu = v.GpuLimited;
            var c = new PopupContent { Time = v.Time, Kind = cpu ? PopupKind.Cpu : PopupKind.Gpu };

            if (cpu && gpu)
            {
                c.Title = "CPU and GPU capped";
                c.Message = $"The CPU gets ~{W(v.CpuLimitWatts)} of {W(v.CpuNominal)}\u202FW; "
                            + $"the GPU limit is {W(v.GpuLimitWatts)} of {W(v.GpuNominal)}\u202FW.";
            }
            else if (cpu)
            {
                c.Title = $"CPU capped by {W(v.CpuCut)}\u202FW";
                c.Message = $"Under load it gets ~{W(v.CpuLimitWatts)}\u202FW instead of {W(v.CpuNominal)}\u202FW"
                            + (v.CpuLimitMhz > 0 ? $", at {Ghz(v.CpuLimitMhz)}\u202FGHz." : ".");
            }
            else
            {
                c.Title = $"GPU capped by {W(v.GpuCut)}\u202FW";
                c.Message = $"Power limit {W(v.GpuLimitWatts)}\u202FW instead of {W(v.GpuNominal)}\u202FW"
                            + (v.GpuHitCap ? " — and the GPU is hitting it." : ".");
            }

            if (cpu)
                c.Bars.Add(CpuBar(v.CpuLimitWatts, v.CpuNominal, approximate: true, highlight: true));
            if (v.GpuKnown && v.GpuNominal > 0 && v.GpuLimitWatts > 0)
                c.Bars.Add(GpuBar(v.GpuLimitWatts, v.GpuNominal, gpu));
            c.Footer = Context(v.OnBattery);
            return c;
        }

        /// <summary>
        /// The Status window shown by clicking the icon. The bars are limits relative to nominal: for the GPU the
        /// driver's current limit, for the CPU the last measurement under load. Current power draw is in the text.
        /// </summary>
        /// <param name="now">Averages over the current (or previous) minute — for the "Now" part.</param>
        public static PopupContent Status(PowerVerdict now, LimitSummary lim, bool paused, DateTime? lastNotifiedUtc)
        {
            var c = new PopupContent();
            string notified = lastNotifiedUtc.HasValue
                ? $"last notification at {Hm(lastNotifiedUtc.Value.ToLocalTime())}"
                : "no notifications yet";

            if (paused)
            {
                c.Title = "Monitoring paused";
                c.Message = "Uncheck “Pause” in the tray menu to watch CPU and GPU power again.";
                c.Footer = notified;
                return c;
            }
            if (now == null || now.Samples == 0)
            {
                c.Title = "Collecting data…";
                c.Message = "The first readings will appear in a couple of seconds.";
                c.Footer = notified;
                return c;
            }

            var cpu = lim.Cpu;
            c.Kind = lim.CpuCut ? PopupKind.Cpu : lim.GpuCut ? PopupKind.Gpu : PopupKind.Info;
            c.Title = Headline(lim);

            string cpuText;
            if (cpu != null && cpu.Capped)
                cpuText = $"Under load {When(cpu.Time)} the CPU got ~{W(cpu.Watts)} of {W(cpu.Nominal)}\u202FW"
                          + (cpu.Mhz > 0 ? $", {Ghz(cpu.Mhz)}\u202FGHz." : ".");
            else if (cpu != null)
                cpuText = $"Under load {When(cpu.Time)} the CPU drew {W(cpu.Watts)}\u202FW — not capped.";
            else if (lim.Measuring)
                cpuText = $"Measuring the CPU limit: {PowerCheck.Seconds} seconds of full load…";
            else if (lim.CpuAvailable)
                cpuText = "The CPU limit isn't measured yet: it only shows under load.";
            else
                cpuText = "CPU power readings are unavailable.";

            var current = new List<string>(2);
            if (now.CpuKnown)
                current.Add($"CPU {W(now.CpuWatts)}\u202FW at {now.CpuLoad:0}% load");
            if (lim.GpuPresent)
                current.Add(now.GpuKnown && now.GpuWatts >= 0
                    ? $"GPU {W(now.GpuWatts)}\u202FW" + (now.GpuHitCap ? " (at the limit)" : "")
                    : "GPU idle" + (lim.GpuStale ? $", limit read {When(lim.GpuTime)}" : ""));
            c.Message = cpuText + (current.Count > 0 ? " Now: " + string.Join(", ", current) + "." : "");
            c.MaxMessageLines = 4;

            if (lim.CpuAvailable)
            {
                c.Bars.Add(cpu == null ? new PopupBar(CpuLabel, -1, lim.Measuring ? "measuring…" : "not measured", false, IconFactory.Amber)
                         : cpu.Capped ? CpuBar(cpu.Watts, cpu.Nominal, approximate: true, highlight: true)
                         : new PopupBar(CpuLabel, 1, "not capped", false, IconFactory.Amber));
            }
            if (lim.GpuPresent)
            {
                c.Bars.Add(lim.GpuKnown ? GpuBar(lim.GpuLimit, lim.GpuNominal, lim.GpuCut)
                         : new PopupBar(GpuLabel, -1, "n/a", false, IconFactory.Violet));
            }
            c.Footer = Context(now.OnBattery);
            return c;
        }

        /// <summary>The main thing — how much the limits are capped by: the Status window title and the menu line.</summary>
        private static string Headline(LimitSummary lim)
        {
            if (lim.CpuCut && lim.GpuCut)
                return $"Capped: CPU −{W(lim.Cpu.Cut)}\u202FW, GPU −{W(lim.GpuCutWatts)}\u202FW";
            if (lim.CpuCut)
                return $"CPU capped by {W(lim.Cpu.Cut)}\u202FW";
            if (lim.GpuCut)
                return $"GPU capped by {W(lim.GpuCutWatts)}\u202FW";
            if (lim.Cpu != null)
                return "No power cap";
            if (!lim.CpuAvailable)
                return lim.GpuKnown ? "GPU not capped" : "No power data";
            if (lim.Measuring)
                return "Measuring the CPU limit…";
            return "CPU limit not measured yet";
        }

        /// <summary>"at 13:38" today, "on December 18 at 13:38" on other days.</summary>
        private static string When(DateTime time) =>
            time.Date == DateTime.Today ? $"at {Hm(time)}" : $"on {time.ToString("MMMM d", En)} at {Hm(time)}";

        private static string Hm(DateTime time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

        // ----- The "Remove cap" button

        public const string ResetActionText = "Remove cap";

        public static PopupContent ResetStarted() => new PopupContent
        {
            Kind = PopupKind.Cpu,
            Title = "Removing the cap…",
            Message = "Confirm the Windows prompt. Then I'll restart the NVIDIA Dynamic Boost driver "
                      + $"and test the CPU under load for {PowerCheck.Seconds} seconds.",
            MaxMessageLines = 4,
        };

        public static PopupContent ResetChecking() => new PopupContent
        {
            Kind = PopupKind.Cpu,
            Title = "Testing the CPU…",
            Message = $"Driver restarted. {PowerCheck.Seconds} seconds of full load — that's when the power limit shows.",
        };

        /// <param name="m">The measurement after the driver restart.</param>
        /// <param name="before">The last measurement before it (null — none).</param>
        public static PopupContent ResetResult(CpuMeasurement m, CpuMeasurement before = null)
        {
            var c = new PopupContent();
            string was = before != null && before.Capped ? $" Before the restart it was ~{W(before.Watts)}\u202FW." : "";
            string mhz = m != null && m.Mhz > 0 ? $", {Ghz(m.Mhz)}\u202FGHz" : "";
            if (m == null)
            {
                c.Title = "Couldn't measure power";
                c.Message = "The driver was restarted, but CPU power couldn't be measured. "
                            + "Check the Status window after some load.";
            }
            else if (!m.Capped)
            {
                c.Title = "CPU power is back";
                c.Message = $"Under load it draws {W(m.Watts)}\u202FW of its {W(m.Nominal)}\u202FW nominal{mhz}.{was}";
                c.Bars.Add(new PopupBar(CpuLabel, 1, "not capped", false, IconFactory.Amber));
            }
            else if (!PowerReset.IsDeepCut(m.Watts, m.Nominal))
            {
                // No deep cap, but under sustained load the CPU doesn't reach its nominal power either.
                bool grew = before != null && before.Capped && m.Watts - before.Watts >= 5;
                c.Kind = grew ? PopupKind.Info : PopupKind.Cpu;
                c.Title = (grew ? "Power went up: ~" : "CPU draws ~") + $"{W(m.Watts)} of {W(m.Nominal)}\u202FW";
                c.Message = $"Under full load it holds ~{W(m.Watts)}\u202FW{mhz} — {W(m.Cut)}\u202FW short of nominal.{was}";
                c.Bars.Add(CpuBar(m.Watts, m.Nominal, approximate: true, highlight: true));
            }
            else
            {
                c.Kind = PopupKind.Cpu;
                c.Title = $"Didn't help: capped by {W(m.Cut)}\u202FW";
                c.Message = $"After the driver restart it still gets ~{W(m.Watts)} of {W(m.Nominal)}\u202FW under load. "
                            + "For now only a reboot removes the cap.";
                c.Bars.Add(CpuBar(m.Watts, m.Nominal, approximate: true, highlight: true));
            }
            return c;
        }

        public static PopupContent ResetFailed(int code)
        {
            var c = new PopupContent { Kind = PopupKind.Cpu };
            switch (code)
            {
                case PowerReset.Canceled:
                    c.Kind = PopupKind.Info;
                    c.Title = "Cap not removed";
                    c.Message = "The driver can't be restarted without confirming the Windows prompt.";
                    break;
                case PowerReset.NothingFound:
                    c.Kind = PopupKind.Info;
                    c.Title = "Nothing to restart";
                    c.Message = "This PC has no NVIDIA Dynamic Boost driver to restart.";
                    break;
                case PowerReset.RebootNeeded:
                    c.Title = "Reboot needed";
                    c.Message = "Windows will restart the driver only after a reboot — and the reboot removes the cap.";
                    break;
                default:
                    c.Title = "Couldn't restart the driver";
                    c.Message = "See the log: tray menu → “Open log”.";
                    break;
            }
            return c;
        }

        /// <summary>A CPU measurement on one line — for the log.</summary>
        public static string DescribeMeasurement(CpuMeasurement m) =>
            m == null ? "no measurement under load"
            : (m.Capped ? $"capped at ~{W(m.Watts)}\u202FW" : $"not capped, {W(m.Watts)}\u202FW") + $" (measured at {Hm(m.Time)})";

        public static PopupContent Welcome(Settings cfg) => new PopupContent
        {
            Kind = PopupKind.Info,
            Title = "CPU Cap is running",
            Message = $"The icon is in the tray. {Capitalize(Every(cfg.CheckIntervalSeconds))} I check whether CPU or GPU "
                      + $"power is capped and notify you at most once every {cfg.CooldownMinutes} min."
                      + (cfg.CheckOnStartup ? $" Soon I'll load the CPU for {PowerCheck.Seconds} s to measure its limit." : ""),
            MaxMessageLines = 4,
        };

        public static PopupContent Demo(string kind)
        {
            var v = new PowerVerdict
            {
                Samples = 30,
                Seconds = 60,
                CpuKnown = true,
                CpuNominal = 35,
                CpuWatts = 12,
                GpuPresent = true,
                GpuKnown = true,
                GpuNominal = 45,
                GpuLimitWatts = 45,
                GpuWatts = 30,
            };
            if (kind != "gpu")
            {
                v.CpuLimited = true;
                v.CpuLimitWatts = 10;
                v.CpuLimitMhz = 1700;
            }
            if (kind == "gpu" || kind == "both")
            {
                v.GpuLimited = true;
                v.GpuLimitWatts = 40;
                v.GpuWatts = 40;
                v.GpuHitCap = true;
            }
            var c = ForVerdict(v);
            c.Title = "Example: " + c.Title;
            return c;
        }

        /// <summary>The menu line under the header: the same as the Status window title.</summary>
        public static string StateLine(LimitSummary lim, bool hasData, bool paused)
        {
            if (paused) return "Paused — notifications are off";
            if (!hasData || lim == null) return "Collecting data…";
            return Headline(lim);
        }

        /// <summary>The menu line with the current power draw.</summary>
        public static string LiveLine(PowerSample? sample, bool gpuPresent)
        {
            if (!sample.HasValue) return "Now: —";
            var s = sample.Value;
            string cpu = s.CpuWatts >= 0 ? $"CPU {W(s.CpuWatts)}\u202FW" : "CPU n/a";
            string gpu = !gpuPresent ? "" : s.GpuRead ? $"GPU {W(s.GpuWatts)}\u202FW" : "GPU idle";
            return "Now: " + (gpu.Length > 0 ? cpu + "  ·  " + gpu : cpu);
        }

        public static string Tooltip(PowerSample? sample, LimitSummary lim, bool paused)
        {
            string text = "CPU Cap";
            if (sample.HasValue && lim != null)
            {
                var s = sample.Value;
                if (lim.CpuAvailable)
                {
                    string limit = lim.Cpu == null ? (lim.Measuring ? "measuring the limit…" : "limit not measured")
                        : lim.Cpu.Capped ? $"under load ~{W(lim.Cpu.Watts)} of {W(lim.Cpu.Nominal)}\u202FW"
                        : "not capped";
                    text += "\nCPU " + (s.CpuWatts >= 0 ? $"{W(s.CpuWatts)}\u202FW" : "n/a") + ", " + limit;
                }
                if (lim.GpuPresent)
                {
                    string limit = !lim.GpuKnown ? "limit n/a"
                        : $"limit {W(lim.GpuLimit)} of {W(lim.GpuNominal)}\u202FW" + (lim.GpuStale ? $" ({Hm(lim.GpuTime)})" : "");
                    text += "\nGPU " + (s.GpuRead ? $"{W(s.GpuWatts)}\u202FW" : "idle") + ", " + limit;
                }
            }
            if (paused) text += "\nPaused";
            return text.Length > 127 ? text.Substring(0, 127) : text;
        }

        public static string Describe(PowerVerdict v)
        {
            string measured = !v.CpuMeasured ? ""
                : v.CpuMeasuredCapped ? $" → under load ~{W(v.CpuLimitWatts)}\u202FW (−{W(v.CpuCut)}\u202FW)"
                : $" → under load {W(v.CpuLoadedWatts)}\u202FW, not capped";
            string cpu = !v.CpuKnown ? "CPU n/a"
                : $"CPU {W(v.CpuWatts)}\u202FW (load {v.CpuLoad:0}%, {Ghz(v.CpuMhz)}\u202FGHz), nominal {W(v.CpuNominal)}\u202FW"
                  + (v.CpuLimited ? $" → CAPPED at ~{W(v.CpuLimitWatts)}\u202FW (−{W(v.CpuCut)}\u202FW)" : measured);
            string gpu = !v.GpuPresent ? "no NVIDIA GPU"
                : !v.GpuKnown ? "GPU not in use"
                : $"GPU {W(v.GpuWatts)}\u202FW (load {v.GpuLoad:0}%), limit {W(v.GpuLimitWatts)} of {W(v.GpuNominal)}\u202FW"
                  + (v.GpuLimited ? $" → CAPPED by {W(v.GpuCut)}\u202FW" : "")
                  + (v.GpuHitCap ? ", hitting the limit" : "");
            return $"{v.Samples} samples in {v.Seconds:0} s | {cpu} | {gpu} | {(v.OnBattery ? "battery" : "AC")}";
        }

        public static string Every(int seconds)
        {
            if (seconds == 60) return "every minute";
            if (seconds % 60 == 0) return $"every {seconds / 60} min";
            return $"every {seconds} s";
        }

        // The bars always show the limit relative to nominal, never the current power draw.
        private const string CpuLabel = "CPU limit";
        private const string GpuLabel = "GPU limit";

        private static PopupBar CpuBar(double watts, double nominal, bool approximate, bool highlight) =>
            new PopupBar(CpuLabel, nominal > 0 ? watts / nominal : -1,
                $"{(approximate ? "~" : "")}{W(watts)} / {W(nominal)}\u202FW", highlight, IconFactory.Amber);

        private static PopupBar GpuBar(double limit, double nominal, bool highlight) =>
            new PopupBar(GpuLabel, nominal > 0 ? limit / nominal : -1, $"{W(limit)} / {W(nominal)}\u202FW", highlight, IconFactory.Violet);

        private static string Context(bool onBattery)
        {
            string mode = PowerContext.ModeName();
            string source = onBattery ? "On battery" : "On AC";
            return mode == null ? source : $"{source} · mode: {mode}";
        }

        /// <summary>Watts: one decimal below 10 W, whole numbers above.</summary>
        public static string W(double watts)
        {
            if (watts < 0) return "n/a";
            return Math.Abs(watts) < 9.95 ? watts.ToString("0.#", En) : watts.ToString("0", En);
        }

        private static string Ghz(double mhz) => mhz > 0 ? (mhz / 1000.0).ToString("0.0", En) : "n/a";

        private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
