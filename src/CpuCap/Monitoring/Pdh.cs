using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CpuCap.Monitoring
{
    /// <summary>The value of one performance counter instance.</summary>
    internal readonly struct PdhItem
    {
        public readonly string Name;
        public readonly double Value;

        public PdhItem(string name, double value)
        {
            Name = name;
            Value = value;
        }
    }

    /// <summary>
    /// A minimal wrapper over PDH (Performance Data Helper) — the same API Performance Monitor uses.
    /// No administrator rights needed.
    /// </summary>
    internal sealed class PdhQuery : IDisposable
    {
        public const uint PDH_NO_DATA = 0x800007D5;

        private IntPtr _handle;
        private readonly List<PdhCounter> _counters = new List<PdhCounter>();

        public PdhQuery()
        {
            uint status = PdhOpenQueryW(null, IntPtr.Zero, out _handle);
            if (status != 0)
                throw new InvalidOperationException($"PdhOpenQuery: 0x{status:X8}");
        }

        /// <summary>The last <see cref="AddCounter"/> error code.</summary>
        public uint LastError { get; private set; }

        /// <summary>Adds a counter by its English path (independent of the Windows language).</summary>
        public PdhCounter AddCounter(string englishPath)
        {
            uint status = PdhAddEnglishCounterW(_handle, englishPath, IntPtr.Zero, out IntPtr counter);
            if (status != 0)
            {
                LastError = status;
                return null;
            }
            var result = new PdhCounter(counter);
            _counters.Add(result);
            return result;
        }

        /// <summary>Takes new readings of all the query's counters. 0 — success.</summary>
        public uint Collect() => PdhCollectQueryData(_handle);

        public void Dispose()
        {
            foreach (var c in _counters) c.Dispose();
            _counters.Clear();
            if (_handle != IntPtr.Zero)
            {
                PdhCloseQuery(_handle);
                _handle = IntPtr.Zero;
            }
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQueryW(string dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
    }

    internal sealed class PdhCounter : IDisposable
    {
        private const uint PDH_MORE_DATA = 0x800007D2;
        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const uint PDH_FMT_NOCAP100 = 0x00008000;
        private const uint PDH_CSTATUS_VALID_DATA = 0x0;
        private const uint PDH_CSTATUS_NEW_DATA = 0x1;

        // sizeof(PDH_FMT_COUNTERVALUE_ITEM_W) = 24 on both x86 and x64:
        // a pointer to the name, then PDH_FMT_COUNTERVALUE (CStatus + a union aligned to 8).
        private const int ItemSize = 24;
        private const int StatusOffset = 8;
        private const int ValueOffset = 16;

        private readonly IntPtr _handle;
        private IntPtr _buffer;
        private uint _bufferSize;

        internal PdhCounter(IntPtr handle)
        {
            _handle = handle;
        }

        /// <summary>
        /// Reads the values of all counter instances (a path with "*").
        /// Instances without valid data (for example, ones that just appeared) are skipped.
        /// </summary>
        public bool ReadArray(List<PdhItem> items)
        {
            items.Clear();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                uint size = _bufferSize;
                uint status = PdhGetFormattedCounterArrayW(_handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100,
                    ref size, out uint count, _buffer);

                if (status == PDH_MORE_DATA)
                {
                    Grow(size);
                    continue;
                }
                if (status != 0)
                    return false;

                for (int i = 0; i < count; i++)
                {
                    IntPtr item = _buffer + i * ItemSize;
                    uint itemStatus = unchecked((uint)Marshal.ReadInt32(item, StatusOffset));
                    if (itemStatus != PDH_CSTATUS_VALID_DATA && itemStatus != PDH_CSTATUS_NEW_DATA)
                        continue;
                    double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, ValueOffset));
                    if (double.IsNaN(value) || double.IsInfinity(value))
                        continue;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    items.Add(new PdhItem(name, value));
                }
                return true;
            }
            return false;
        }

        /// <summary>Reads a single-instance counter (for example, "_Total").</summary>
        public bool ReadValue(out double value)
        {
            value = 0;
            uint status = PdhGetFormattedCounterValue(_handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out CounterValue result);
            if (status != 0 || (result.CStatus != PDH_CSTATUS_VALID_DATA && result.CStatus != PDH_CSTATUS_NEW_DATA))
                return false;
            if (double.IsNaN(result.DoubleValue) || double.IsInfinity(result.DoubleValue))
                return false;
            value = result.DoubleValue;
            return true;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CounterValue
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double DoubleValue;
        }

        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out CounterValue value);

        private void Grow(uint required)
        {
            if (_buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_buffer);
            // Headroom: the number of instances can grow between calls.
            _bufferSize = required + required / 4 + 4096;
            _buffer = Marshal.AllocHGlobal((int)_bufferSize);
        }

        public void Dispose()
        {
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _bufferSize = 0;
            }
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format,
            ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);
    }
}
