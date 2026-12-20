using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CpuCap.Monitoring
{
    /// <summary>
    /// NVIDIA Management Library (nvml.dll ships with the NVIDIA driver).
    /// Gives exact values: the current (enforced) power limit, the default and maximum limits,
    /// power draw and clock throttle reasons.
    /// </summary>
    internal sealed class Nvml : IDisposable
    {
        public const ulong ReasonIdle = 0x1;
        public const ulong ReasonSwPowerCap = 0x4;
        public const ulong ReasonHwSlowdown = 0x8;
        public const ulong ReasonSwThermal = 0x20;
        public const ulong ReasonHwThermal = 0x40;
        public const ulong ReasonPowerBrake = 0x80;

        internal sealed class Device
        {
            public IntPtr Handle;
            public string Name;
            public bool Laptop;
            public double DefaultWatts;
            public double MinWatts;
            public double MaxWatts;
        }

        internal struct Reading
        {
            public double Watts;
            public double LimitWatts;
            public ulong Reasons;
        }

        private static readonly object ResolverLock = new object();
        private static bool _resolverSet;
        private bool _open;

        public List<Device> Devices { get; } = new List<Device>();

        public static Nvml TryOpen()
        {
            EnsureResolver();
            try
            {
                int rc = nvmlInit_v2();
                if (rc != 0)
                {
                    Log.Info($"NVML is unavailable (code {rc}) — NVIDIA GPU limits won't be shown");
                    return null;
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is BadImageFormatException)
            {
                return null; // no NVIDIA GPU (or no driver)
            }

            var nvml = new Nvml { _open = true };
            try
            {
                if (nvmlDeviceGetCount_v2(out uint count) == 0)
                {
                    for (uint i = 0; i < count && i < 8; i++)
                    {
                        if (nvmlDeviceGetHandleByIndex_v2(i, out IntPtr handle) != 0)
                            continue;
                        var buffer = new byte[96];
                        string name = nvmlDeviceGetName(handle, buffer, (uint)buffer.Length) == 0 ? CString(buffer) : "NVIDIA GPU";
                        var device = new Device
                        {
                            Handle = handle,
                            Name = name,
                            Laptop = name.IndexOf("Laptop", StringComparison.OrdinalIgnoreCase) >= 0
                                     || name.IndexOf("Max-Q", StringComparison.OrdinalIgnoreCase) >= 0
                                     || name.IndexOf("Mobile", StringComparison.OrdinalIgnoreCase) >= 0,
                        };
                        if (nvmlDeviceGetPowerManagementDefaultLimit(handle, out uint defaultLimit) == 0)
                            device.DefaultWatts = defaultLimit / 1000.0;
                        if (nvmlDeviceGetPowerManagementLimitConstraints(handle, out uint minLimit, out uint maxLimit) == 0)
                        {
                            device.MinWatts = minLimit / 1000.0;
                            device.MaxWatts = maxLimit / 1000.0;
                        }
                        nvml.Devices.Add(device);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("NVML error", ex);
            }
            return nvml;
        }

        /// <summary>Current readings. Call only when the GPU is busy anyway: a query wakes a sleeping GPU.</summary>
        public bool Read(Device device, out Reading reading)
        {
            reading = default;
            if (nvmlDeviceGetEnforcedPowerLimit(device.Handle, out uint limit) != 0
                && nvmlDeviceGetPowerManagementLimit(device.Handle, out limit) != 0)
                return false;
            reading.LimitWatts = limit / 1000.0;
            reading.Watts = nvmlDeviceGetPowerUsage(device.Handle, out uint usage) == 0 ? usage / 1000.0 : -1;
            reading.Reasons = nvmlDeviceGetCurrentClocksThrottleReasons(device.Handle, out ulong reasons) == 0 ? reasons : 0;
            return true;
        }

        public void Dispose()
        {
            if (!_open) return;
            _open = false;
            try { nvmlShutdown(); } catch { }
        }

        private static string CString(byte[] buffer)
        {
            int length = Array.IndexOf(buffer, (byte)0);
            return Encoding.UTF8.GetString(buffer, 0, length >= 0 ? length : buffer.Length).Trim();
        }

        /// <summary>nvml.dll is loaded only from the NVIDIA driver's system folders (never from next to the app).</summary>
        private static void EnsureResolver()
        {
            lock (ResolverLock)
            {
                if (_resolverSet) return;
                _resolverSet = true;
                NativeLibrary.SetDllImportResolver(typeof(Nvml).Assembly, (name, assembly, searchPath) =>
                {
                    if (!string.Equals(name, Library, StringComparison.OrdinalIgnoreCase))
                        return IntPtr.Zero; // other libraries load as usual
                    string[] candidates =
                    {
                        Path.Combine(Environment.SystemDirectory, Library),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", Library),
                    };
                    foreach (string candidate in candidates)
                    {
                        if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
                            return handle;
                    }
                    return IntPtr.Zero;
                });
            }
        }

        private const string Library = "nvml.dll";

        [DllImport(Library)] private static extern int nvmlInit_v2();
        [DllImport(Library)] private static extern int nvmlShutdown();
        [DllImport(Library)] private static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport(Library)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport(Library)] private static extern int nvmlDeviceGetName(IntPtr device, [Out] byte[] name, uint length);
        [DllImport(Library)] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport(Library)] private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
        [DllImport(Library)] private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);
        [DllImport(Library)] private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint milliwatts);
        [DllImport(Library)] private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint minMilliwatts, out uint maxMilliwatts);
        [DllImport(Library)] private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
    }
}
