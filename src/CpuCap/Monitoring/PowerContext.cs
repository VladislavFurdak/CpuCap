using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CpuCap.Monitoring
{
    /// <summary>The laptop's power source and the Windows power mode — common reasons for capped limits.</summary>
    internal static class PowerContext
    {
        private static readonly Guid BestEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static readonly Guid BetterPerformance = new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f");
        private static readonly Guid BestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        public static bool OnBattery
        {
            get
            {
                try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }
                catch { return false; }
            }
        }

        /// <summary>The Windows power mode (Settings → System → Power), if known.</summary>
        public static string ModeName()
        {
            try
            {
                if (PowerGetEffectiveOverlayScheme(out Guid mode) != 0)
                    return null;
                if (mode == BestEfficiency) return "best power efficiency";
                if (mode == BestPerformance) return "best performance";
                if (mode == BetterPerformance || mode == Guid.Empty) return "balanced";
                return null;
            }
            catch
            {
                return null; // an older Windows without power modes
            }
        }

        public static string Describe()
        {
            string source = OnBattery ? "On battery" : "On AC";
            string mode = ModeName();
            return mode == null ? source : $"{source} · Windows mode: {mode}";
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlaySchemeGuid);
    }
}
