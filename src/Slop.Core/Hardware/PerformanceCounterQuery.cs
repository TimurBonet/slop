using System.Runtime.InteropServices;

namespace Slop.Core.Hardware;

/// <summary>One Windows performance counter, addressed by its English name on any Windows language.</summary>
internal sealed class PerformanceCounterQuery : IDisposable
{
    private const uint Success = 0;
    private const uint MoreData = 0x800007D2;
    private const uint FormatDouble = 0x00000200;

    private readonly IntPtr _query;
    private readonly IntPtr _counter;

    public PerformanceCounterQuery(string path)
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) == Success)
        {
            _ = PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out _counter);
            _ = PdhCollectQueryData(_query);
        }
    }

    /// <summary>Sum over all instances; 0 when Windows does not have the counter.</summary>
    public double ReadSum()
    {
        if (_counter == IntPtr.Zero || PdhCollectQueryData(_query) != Success)
        {
            return 0;
        }

        var size = 0u;
        if (PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref size, out _, IntPtr.Zero) != MoreData)
        {
            return 0;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref size, out var count, buffer) != Success)
            {
                return 0;
            }

            var itemSize = Marshal.SizeOf<CounterItem>();
            return Enumerable.Range(0, (int)count)
                .Select(index => Marshal.PtrToStructure<CounterItem>(buffer + (index * itemSize)))
                .Where(item => item.Status <= 1)
                .Sum(item => item.Value);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            _ = PdhCloseQuery(_query);
        }
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }
}
