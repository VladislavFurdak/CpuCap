using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CpuCap.Monitoring;

namespace CpuCap
{
    /// <summary>
    /// The "Remove cap" button. A deep CPU cap (down to ~10 of 35 W) goes away after a Windows reboot; this is
    /// an attempt to get the same without rebooting: restart the NVIDIA Dynamic Boost driver
    /// (NVIDIA Platform Controllers and Framework), which shifts power between the CPU and the GPU.
    /// While the CPU is capped, the GPU limit sits at exactly 40 W, and without the cap it floats — hence the
    /// suspicion. AMD PMF can't be restarted without a reboot (Windows asks for one), so the button leaves it
    /// alone. Administrator rights are needed, so the restart runs in a separate copy of the app started
    /// through the UAC prompt.
    /// </summary>
    internal static class PowerReset
    {
        public const string Argument = "--reset-power";

        public const int Done = 0;
        public const int Canceled = 1;
        public const int NothingFound = 2;
        public const int Failed = 3;
        public const int RebootNeeded = 4;

        /// <summary>The button shows only when the CPU gets less than this share of its nominal power.</summary>
        public const double DeepCutShare = 0.5;

        private const int ErrorCancelled = 1223;

        private static readonly (string Prefix, string Name)[] Targets =
        {
            (@"ACPI\NVDA0820\", "NVIDIA Dynamic Boost"),
        };

        /// <summary>A deep cap — the kind a reboot removed (for example, ~10 of 35 W).</summary>
        public static bool IsDeepCut(double watts, double nominal) =>
            nominal > 0 && watts >= 0 && watts < nominal * DeepCutShare;

        /// <summary>The drivers the button restarts (the lookup works without administrator rights).</summary>
        public static List<(string Id, string Name)> FindDevices()
        {
            try
            {
                return Match(ListDeviceIds("ACPI"));
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't list the devices", ex);
                return new List<(string, string)>();
            }
        }

        public static List<(string Id, string Name)> Match(IEnumerable<string> deviceIds)
        {
            var ids = new List<string>(deviceIds);
            var found = new List<(string, string)>();
            foreach (var (prefix, name) in Targets)
            {
                foreach (string id in ids)
                {
                    if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        found.Add((id, name));
                }
            }
            return found;
        }

        /// <summary>Restarts the drivers with administrator rights (the UAC prompt) and waits for the result.</summary>
        public static Task<int> RunElevatedAsync() => Task.Run(() =>
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath, Argument)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            try
            {
                using (var process = Process.Start(psi))
                {
                    if (process == null || !process.WaitForExit(120_000))
                        return Failed;
                    return process.ExitCode;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return Canceled; // the user clicked "No" in the UAC prompt
            }
        });

        /// <summary>Runs in the copy of the app that has administrator rights.</summary>
        public static int Run()
        {
            var devices = FindDevices();
            if (devices.Count == 0)
            {
                Log.Info("Removing the cap: no NVIDIA Dynamic Boost driver found");
                return NothingFound;
            }

            // One restarted driver is enough to check whether the power came back.
            int restarted = 0, rebootNeeded = 0;
            foreach (var (id, name) in devices)
            {
                int code;
                string detail;
                try
                {
                    code = RestartDevice(id, out detail);
                }
                catch (Exception ex)
                {
                    code = Failed;
                    detail = ex.Message;
                }
                Log.Info($"Removing the cap: restarting {name} ({id}) — {detail}");
                if (code == Done)
                    restarted++;
                else if (code == RebootNeeded)
                    rebootNeeded++;
            }
            return restarted > 0 ? Done : rebootNeeded > 0 ? RebootNeeded : Failed;
        }

        /// <summary>Restarts a device the way Device Manager does: a property change that restarts the driver.</summary>
        private static int RestartDevice(string deviceId, out string detail)
        {
            IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            if (set == InvalidHandle)
            {
                detail = Win32Message();
                return Failed;
            }
            try
            {
                var device = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiOpenDeviceInfoW(set, deviceId, IntPtr.Zero, 0, ref device))
                {
                    detail = "not found: " + Win32Message();
                    return Failed;
                }

                var change = new SP_PROPCHANGE_PARAMS
                {
                    Header = new SP_CLASSINSTALL_HEADER
                    {
                        cbSize = Marshal.SizeOf<SP_CLASSINSTALL_HEADER>(),
                        InstallFunction = DifPropertyChange,
                    },
                    StateChange = DicsPropChange,
                    Scope = DicsFlagConfigSpecific,
                };
                if (!SetupDiSetClassInstallParamsW(set, ref device, ref change, Marshal.SizeOf<SP_PROPCHANGE_PARAMS>())
                    || !SetupDiCallClassInstaller(DifPropertyChange, set, ref device))
                {
                    detail = "error: " + Win32Message();
                    return Failed;
                }

                var install = new SP_DEVINSTALL_PARAMS { cbSize = Marshal.SizeOf<SP_DEVINSTALL_PARAMS>() };
                if (SetupDiGetDeviceInstallParamsW(set, ref device, ref install)
                    && (install.Flags & (DiNeedRestart | DiNeedReboot)) != 0)
                {
                    detail = "Windows will restart it only after a reboot";
                    return RebootNeeded;
                }
                detail = "restarted";
                return Done;
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
        }

        private static string Win32Message()
        {
            int code = Marshal.GetLastWin32Error();
            return $"{new Win32Exception(code).Message} (0x{code:X})";
        }

        private static List<string> ListDeviceIds(string enumerator)
        {
            const uint flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (CM_Get_Device_ID_List_SizeW(out uint length, enumerator, flags) != CrSuccess || length == 0)
                    break;
                var buffer = new char[length];
                int cr = CM_Get_Device_ID_ListW(enumerator, buffer, length, flags);
                if (cr == CrBufferSmall)
                    continue; // a new device appeared while the size was being read
                if (cr != CrSuccess)
                    break;
                return SplitMultiString(buffer);
            }
            return new List<string>();
        }

        /// <summary>Strings separated by a null character; an empty string ends the list.</summary>
        public static List<string> SplitMultiString(char[] buffer)
        {
            var result = new List<string>();
            int start = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i] != '\0')
                    continue;
                if (i == start)
                    break;
                result.Add(new string(buffer, start, i - start));
                start = i + 1;
            }
            return result;
        }

        // ----- CfgMgr32 and SetupAPI

        private const int CrSuccess = 0;
        private const int CrBufferSmall = 0x1A;
        private const uint CmGetIdListFilterEnumerator = 0x1;
        private const uint CmGetIdListFilterPresent = 0x100;

        private static readonly IntPtr InvalidHandle = new IntPtr(-1);
        private const int DifPropertyChange = 0x12;
        private const int DicsPropChange = 3;
        private const int DicsFlagConfigSpecific = 2;
        private const int DiNeedRestart = 0x80;
        private const int DiNeedReboot = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public int DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_CLASSINSTALL_HEADER
        {
            public int cbSize;
            public int InstallFunction;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_PROPCHANGE_PARAMS
        {
            public SP_CLASSINSTALL_HEADER Header;
            public int StateChange;
            public int Scope;
            public int HwProfile;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SP_DEVINSTALL_PARAMS
        {
            public int cbSize;
            public int Flags;
            public int FlagsEx;
            public IntPtr hwndParent;
            public IntPtr InstallMsgHandler;
            public IntPtr InstallMsgHandlerContext;
            public IntPtr FileQueue;
            public UIntPtr ClassInstallReserved;
            public int Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string DriverPath;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiOpenDeviceInfoW(IntPtr deviceInfoSet, string deviceInstanceId, IntPtr hwndParent,
            int openFlags, ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiSetClassInstallParamsW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
            ref SP_PROPCHANGE_PARAMS classInstallParams, int classInstallParamsSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiCallClassInstaller(int installFunction, IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstallParamsW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
            ref SP_DEVINSTALL_PARAMS deviceInstallParams);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
    }

    /// <summary>
    /// The check after "Remove cap" and at startup: a few seconds of full load on all cores and a power
    /// measurement — the CPU limit only shows under load.
    /// </summary>
    internal static class PowerCheck
    {
        public const int Seconds = 10;

        public static PowerVerdict Measure(Settings cfg, int seconds = Seconds)
        {
            var check = cfg.Clone();
            check.SampleIntervalSeconds = 2; // 5 readings are enough for a measurement — there are ~8 here, one per second
            using (var sampler = new PowerSampler())
            {
                var detector = new PowerDetector();
                sampler.Prime();
                var clock = Stopwatch.StartNew();
                long endMs = seconds * 1000L;
                var threads = new List<Thread>();
                for (int i = 0; i < Environment.ProcessorCount; i++)
                {
                    var thread = new Thread(() =>
                    {
                        while (clock.ElapsedMilliseconds < endMs)
                        {
                        }
                    })
                    { IsBackground = true, Name = "CPU Cap check" };
                    threads.Add(thread);
                    thread.Start();
                }
                while (clock.ElapsedMilliseconds < endMs - 200)
                {
                    Thread.Sleep(1000);
                    var sample = sampler.Take(false);
                    if (clock.ElapsedMilliseconds > 1500) // during the first second the load is still ramping up
                        detector.Add(sample);
                }
                foreach (var thread in threads)
                    thread.Join();
                return detector.Evaluate(check, sampler.Gpu, 0, seconds);
            }
        }
    }
}
