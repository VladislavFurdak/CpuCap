using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CpuCap.Monitoring
{
    /// <summary>
    /// GPUs by adapter LUID (via DXGI). Needed to tell from the "GPU Engine" counters whether the discrete
    /// NVIDIA GPU is busy — without calling its driver and waking a sleeping GPU.
    /// </summary>
    internal static class GpuAdapters
    {
        public const uint VendorNvidia = 0x10DE;
        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        internal sealed class Info
        {
            public string Name;
            public uint VendorId;
        }

        /// <summary>The key is the LUID in the counters' format: "0xHHHHHHHH_0xLLLLLLLL".</summary>
        public static Dictionary<string, Info> Enumerate()
        {
            var result = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
            object factoryObject = null;
            try
            {
                Guid iid = typeof(IDXGIFactory1).GUID;
                if (CreateDXGIFactory1(ref iid, out factoryObject) < 0 || factoryObject == null)
                    return result;

                var factory = (IDXGIFactory1)factoryObject;
                for (uint i = 0; i < 16; i++)
                {
                    if (factory.EnumAdapters1(i, out IDXGIAdapter1 adapter) < 0 || adapter == null)
                        break; // DXGI_ERROR_NOT_FOUND — no more adapters
                    try
                    {
                        if (adapter.GetDesc1(out DXGI_ADAPTER_DESC1 desc) < 0)
                            continue;
                        if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0)
                            continue;
                        string key = LuidKey(unchecked((uint)desc.AdapterLuidHigh), desc.AdapterLuidLow);
                        if (!result.ContainsKey(key))
                            result[key] = new Info { Name = (desc.Description ?? "").Trim(), VendorId = desc.VendorId };
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(adapter);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't enumerate the GPUs", ex);
            }
            finally
            {
                if (factoryObject != null && Marshal.IsComObject(factoryObject))
                    Marshal.ReleaseComObject(factoryObject);
            }
            return result;
        }

        public static string LuidKey(uint high, uint low) => $"0x{high:X8}_0x{low:X8}";

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object factory);

        // The placeholder methods only keep the vtable slots in the right order.
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            void EnumAdapters();
            void MakeWindowAssociation();
            void GetWindowAssociation();
            void CreateSwapChain();
            void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
            [PreserveSig] int IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            void EnumOutputs();
            void GetDesc();
            void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public uint AdapterLuidLow;
            public int AdapterLuidHigh;
            public uint Flags;
        }
    }
}
