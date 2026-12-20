using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CpuCap.Monitoring;

namespace CpuCap
{
    /// <summary>
    /// Settings in %LOCALAPPDATA%\CPU Cap\settings.ini. The file is re-read automatically,
    /// so nominal values and thresholds can be tuned without restarting the app.
    /// </summary>
    internal sealed class Settings
    {
        public int CheckIntervalSeconds = 60;
        public int SampleIntervalSeconds = 2;
        public int CooldownMinutes = 15;
        public int PopupSeconds = 10;
        public bool NotifyCpu = true;
        public bool NotifyGpu = true;
        public bool CheckOnStartup = true;
        public double CpuNominalWatts;   // 0 — detect from the CPU model
        public double GpuNominalWatts;   // 0 — take from the NVIDIA driver
        public int MinLimitWatts = 3;
        public int CpuLoadPercent = 80;
        public int GpuLoadPercent = 30;
        public int SustainPercent = 50;

        public static string DataDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CPU Cap");

        public static string FilePath => Path.Combine(DataDir, "settings.ini");

        public Settings Clone() => (Settings)MemberwiseClone();

        /// <summary>The file's modification time — to notice edits and re-read it.</summary>
        public static DateTime Stamp()
        {
            try { return File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath))
                {
                    s.Save();
                    return s;
                }

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[')
                        continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;
                    string value = line.Substring(eq + 1);
                    int comment = value.IndexOf(';');
                    if (comment >= 0)
                        value = value.Substring(0, comment);
                    values[line.Substring(0, eq).Trim()] = value.Trim();
                }

                s.CheckIntervalSeconds = Int(values, nameof(CheckIntervalSeconds), s.CheckIntervalSeconds);
                s.SampleIntervalSeconds = Int(values, nameof(SampleIntervalSeconds), s.SampleIntervalSeconds);
                s.CooldownMinutes = Int(values, nameof(CooldownMinutes), s.CooldownMinutes);
                s.PopupSeconds = Int(values, nameof(PopupSeconds), s.PopupSeconds);
                s.NotifyCpu = Bool(values, nameof(NotifyCpu), s.NotifyCpu);
                s.NotifyGpu = Bool(values, nameof(NotifyGpu), s.NotifyGpu);
                s.CheckOnStartup = Bool(values, nameof(CheckOnStartup), s.CheckOnStartup);
                s.CpuNominalWatts = Num(values, nameof(CpuNominalWatts), s.CpuNominalWatts);
                s.GpuNominalWatts = Num(values, nameof(GpuNominalWatts), s.GpuNominalWatts);
                s.MinLimitWatts = Int(values, nameof(MinLimitWatts), s.MinLimitWatts);
                s.CpuLoadPercent = Int(values, nameof(CpuLoadPercent), s.CpuLoadPercent);
                s.GpuLoadPercent = Int(values, nameof(GpuLoadPercent), s.GpuLoadPercent);
                s.SustainPercent = Int(values, nameof(SustainPercent), s.SustainPercent);
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't read the settings, using the defaults", ex);
            }
            s.Normalize();
            return s;
        }

        public void Save()
        {
            Normalize();
            string cpuAuto = CpuInfo.AutoTdp > 0
                ? $"for \"{CpuInfo.Name}\" that is {CpuInfo.AutoTdp:0} W"
                : $"it couldn't be detected for \"{CpuInfo.Name}\" — set it manually";
            string text =
$@"; CPU Cap settings
; The file is re-read automatically: changes apply within a minute.
; Delete the file to restore the defaults.

; How often to check whether power is capped, in seconds (default 60 — once a minute)
CheckIntervalSeconds={CheckIntervalSeconds}
; How often to take readings within that interval, in seconds (default 2)
SampleIntervalSeconds={SampleIntervalSeconds}
; Show a notification at most once every N minutes (default 15)
CooldownMinutes={CooldownMinutes}
; How many seconds a notification stays on screen (default 10)
PopupSeconds={PopupSeconds}

; Notify when CPU / GPU power is capped (true or false)
NotifyCpu={B(NotifyCpu)}
NotifyGpu={B(NotifyGpu)}
; Measure the CPU limit at startup: 10 seconds of full load on all cores (true or false)
CheckOnStartup={B(CheckOnStartup)}

; ----- Nominal power, W (0 — detect automatically)
; CPU: by default the typical TDP of the model ({cpuAuto}).
CpuNominalWatts={F(CpuNominalWatts)}
; NVIDIA GPU: on laptops the driver's maximum limit (with Dynamic Boost), on desktops the default one.
GpuNominalWatts={F(GpuNominalWatts)}

; ----- Thresholds
; Report a cap of at least N watts (default 3)
MinLimitWatts={MinLimitWatts}
; CPU load (%) at which its power draw shows the active limit (default 80)
CpuLoadPercent={CpuLoadPercent}
; GPU load (%) at which a capped GPU limit matters (default 30)
GpuLoadPercent={GpuLoadPercent}
; Share of the interval (%) a cap must last to trigger a notification (default 50)
SustainPercent={SustainPercent}
";
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(FilePath, text, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't save the settings", ex);
            }
        }

        private void Normalize()
        {
            CheckIntervalSeconds = Math.Clamp(CheckIntervalSeconds, 10, 3600);
            SampleIntervalSeconds = Math.Clamp(SampleIntervalSeconds, 1, 30);
            if (SampleIntervalSeconds * 3 > CheckIntervalSeconds)
                SampleIntervalSeconds = Math.Max(1, CheckIntervalSeconds / 3);
            CooldownMinutes = Math.Clamp(CooldownMinutes, 0, 1440);
            PopupSeconds = Math.Clamp(PopupSeconds, 3, 120);
            CpuNominalWatts = Math.Clamp(CpuNominalWatts, 0, 1000);
            GpuNominalWatts = Math.Clamp(GpuNominalWatts, 0, 2000);
            MinLimitWatts = Math.Clamp(MinLimitWatts, 1, 200);
            CpuLoadPercent = Math.Clamp(CpuLoadPercent, 30, 100);
            GpuLoadPercent = Math.Clamp(GpuLoadPercent, 0, 100);
            SustainPercent = Math.Clamp(SustainPercent, 10, 100);
        }

        private static string B(bool value) => value ? "true" : "false";

        private static string F(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

        private static int Int(Dictionary<string, string> values, string key, int fallback) =>
            values.TryGetValue(key, out string v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
                ? result
                : fallback;

        private static double Num(Dictionary<string, string> values, string key, double fallback) =>
            values.TryGetValue(key, out string v)
            && double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double result)
                ? result
                : fallback;

        private static bool Bool(Dictionary<string, string> values, string key, bool fallback)
        {
            if (!values.TryGetValue(key, out string v))
                return fallback;
            switch (v.Trim().ToLowerInvariant())
            {
                case "true": case "1": case "yes": case "on":
                    return true;
                case "false": case "0": case "no": case "off":
                    return false;
                default:
                    return fallback;
            }
        }
    }
}
