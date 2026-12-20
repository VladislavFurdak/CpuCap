using System;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CpuCap.Monitoring
{
    /// <summary>The CPU model and its nominal power (TDP), derived from the model name.</summary>
    internal static class CpuInfo
    {
        public static string Name { get; } = ReadName();

        /// <summary>Nominal power from the model name, W; 0 — couldn't be determined.</summary>
        public static double AutoTdp { get; } = GuessTdp(Name);

        private static string ReadName()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (key?.GetValue("ProcessorNameString") is string name)
                        return Regex.Replace(name, @"\s+", " ").Trim();
                }
            }
            catch
            {
                // no registry access — the name is unknown
            }
            return "CPU";
        }

        /// <summary>
        /// Typical TDP by model suffix (AMD: 7735HS → 35 W; Intel: 13700H → 45 W).
        /// This is the default; the exact nominal value can be set in the settings (CpuNominalWatts).
        /// </summary>
        public static double GuessTdp(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return 0;
            string n = " " + Regex.Replace(name.ToUpperInvariant(), @"\s+", " ") + " ";

            if (n.Contains("RYZEN"))
            {
                if (n.Contains(" AI MAX"))
                    return 55;
                if (n.Contains(" AI "))
                    return 28;
                var m = Regex.Match(n, @"\b(\d{4})(HX3D|HX|HS|H|U|X3D|XT|X|GE|G|F)?\b");
                if (!m.Success)
                    return 0;
                string model = m.Groups[1].Value;
                int series = model[0] - '0';
                switch (m.Groups[2].Value)
                {
                    case "HX3D":
                    case "HX": return series >= 7 ? 55 : 45;
                    case "HS": return 35;
                    case "H": return 45;
                    case "U": return series >= 7 && (model[2] >= '4' || model.EndsWith("35", StringComparison.Ordinal)) ? 28 : 15;
                    case "X3D": return 120;
                    case "XT":
                    case "X": return 105;
                    case "GE": return 35;
                    default: return 65;
                }
            }

            if (n.Contains("INTEL"))
            {
                bool ultra = n.Contains("ULTRA");
                var m = Regex.Match(n, @"\b(\d{3,5})(HX|HK|HS|H|P|U|V|Y|KF|KS|K|F|T|E)?\b");
                if (!m.Success)
                    return 0;
                switch (m.Groups[2].Value)
                {
                    case "HX": return 55;
                    case "HK":
                    case "HS":
                    case "H": return ultra ? 28 : 45;
                    case "P": return 28;
                    case "U": return 15;
                    case "V": return 17;
                    case "Y": return 7;
                    case "KF":
                    case "KS":
                    case "K": return 125;
                    case "T": return 35;
                    default: return 65;
                }
            }

            return 0;
        }
    }
}
