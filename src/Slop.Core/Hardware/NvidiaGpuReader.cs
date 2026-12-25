using System.Runtime.InteropServices;
using System.Text;

namespace Slop.Core.Hardware;

/// <summary>Reads NVIDIA cards through NVML, the library installed with the driver.</summary>
internal sealed class NvidiaGpuReader
{
    private const int Success = 0;
    private const int GpuTemperature = 0;
    private const int NameLength = 96;

    private readonly List<(IntPtr Handle, string Name)> _devices = [];

    public NvidiaGpuReader()
    {
        try
        {
            if (nvmlInit_v2() != Success || nvmlDeviceGetCount_v2(out var count) != Success)
            {
                return;
            }

            for (var index = 0u; index < count; index++)
            {
                AddDevice(index);
            }
        }
        catch (DllNotFoundException)
        {
            // No NVIDIA driver on this computer.
        }
    }

    public IReadOnlyList<GpuSnapshot> Read()
    {
        var result = new List<GpuSnapshot>();
        foreach (var (handle, name) in _devices)
        {
            if (nvmlDeviceGetMemoryInfo(handle, out var memory) != Success)
            {
                continue;
            }

            var load = nvmlDeviceGetUtilizationRates(handle, out var utilization) == Success ? utilization.Gpu : 0;
            var hasTemperature = nvmlDeviceGetTemperature(handle, GpuTemperature, out var temperature) == Success;
            result.Add(new GpuSnapshot(name, (long)memory.Total, (long)memory.Used, load, hasTemperature ? temperature : 0));
        }

        return result;
    }

    private void AddDevice(uint index)
    {
        if (nvmlDeviceGetHandleByIndex_v2(index, out var handle) != Success)
        {
            return;
        }

        var name = new byte[NameLength];
        var hasName = nvmlDeviceGetName(handle, name, NameLength) == Success;
        _devices.Add((handle, hasName ? Encoding.UTF8.GetString(name).TrimEnd('\0') : "NVIDIA"));
    }

    [DllImport("nvml.dll")]
    private static extern int nvmlInit_v2();

    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetCount_v2(out uint count);

    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temperature);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }
}
