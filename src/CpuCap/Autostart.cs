using System;
using Microsoft.Win32;

namespace CpuCap
{
    /// <summary>Autostart via HKCU\...\Run (the installer creates the same value).</summary>
    internal static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        public const string ValueName = "CPU Cap";

        private static string Command => $"\"{Environment.ProcessPath}\" --autostart";

        public static bool IsEnabled()
        {
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    if (!(run?.GetValue(ValueName) is string value) || value.Length == 0)
                        return false;
                }
                // If autostart is disabled in Task Manager → Startup apps, Windows won't launch the app.
                using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                {
                    if (approved?.GetValue(ValueName) is byte[] state && state.Length > 0 && (state[0] & 1) == 1)
                        return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void Set(bool enabled)
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    run.SetValue(ValueName, Command, RegistryValueKind.String);
                else
                    run.DeleteValue(ValueName, false);
            }
            // Clear the "Disabled" mark left by Task Manager.
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                approved?.DeleteValue(ValueName, false);
        }
    }
}
