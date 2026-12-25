using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Slop.Core.Hardware;

/// <summary>Current load of the processor, memory, video card and the disk with models.</summary>
public sealed class SystemMonitor : IDisposable
{
    private const int CoreRelationship = 0;
    private const string CpuKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";

    private readonly Lock _lock = new();
    private readonly NvidiaGpuReader _nvidia = new();
    private readonly WindowsGpuReader _windows = new();
    private readonly string _cpuName = ReadCpuName();
    private readonly int _cpuCores = CountPhysicalCores();
    private readonly string _modelsFolder = FindModelsFolder();
    private (long Idle, long Total) _previousCpu = ReadCpuTimes();
    private double _cpuLoad;

    public SystemSnapshot Read()
    {
        lock (_lock)
        {
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            GlobalMemoryStatusEx(ref memory);
            var ramTotal = (long)memory.TotalPhysical;
            var (pageFileMaximum, pageFileDiskFree) = PageFile.Read(ramTotal);
            var pageFileGrowth = pageFileMaximum - ((long)memory.TotalPageFile - ramTotal);
            var gpus = _nvidia.Read();
            var (diskTotal, diskFree) = ReadDisk(_modelsFolder);
            return new SystemSnapshot
            {
                CpuName = _cpuName,
                CpuCores = _cpuCores,
                CpuThreads = Environment.ProcessorCount,
                CpuLoad = ReadCpuLoad(),
                RamTotal = ramTotal,
                RamAvailable = (long)memory.AvailablePhysical,
                CommitAvailable = (long)memory.AvailablePageFile + Math.Clamp(pageFileGrowth, 0, pageFileDiskFree),
                PageFileMaximum = pageFileMaximum,
                Gpus = gpus.Count > 0 ? gpus : _windows.Read(),
                ModelsFolder = _modelsFolder,
                DiskTotal = diskTotal,
                DiskFree = diskFree,
            };
        }
    }

    public void Dispose() => _windows.Dispose();

    private double ReadCpuLoad()
    {
        var current = ReadCpuTimes();
        var total = current.Total - _previousCpu.Total;
        if (total > 0)
        {
            _cpuLoad = 100.0 * (total - (current.Idle - _previousCpu.Idle)) / total;
            _previousCpu = current;
        }

        return _cpuLoad;
    }

    private static (long Idle, long Total) ReadCpuTimes()
    {
        // Kernel time already includes idle time.
        GetSystemTimes(out var idle, out var kernel, out var user);
        return (idle, kernel + user);
    }

    private static (long Total, long Free) ReadDisk(string folder)
    {
        var root = Path.GetPathRoot(folder);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return (0, 0);
        }

        var drive = new DriveInfo(root);
        return drive.IsReady ? (drive.TotalSize, drive.AvailableFreeSpace) : (0, 0);
    }

    private static string FindModelsFolder()
    {
        var configured = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models")
            : Path.GetFullPath(configured);
    }

    private static string ReadCpuName()
    {
        using var key = Registry.LocalMachine.OpenSubKey(CpuKey);
        return (key?.GetValue("ProcessorNameString") as string ?? "Процессор").Trim();
    }

    private static int CountPhysicalCores()
    {
        var size = 0u;
        GetLogicalProcessorInformation(IntPtr.Zero, ref size);
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!GetLogicalProcessorInformation(buffer, ref size))
            {
                return Environment.ProcessorCount;
            }

            var itemSize = Marshal.SizeOf<ProcessorInformation>();
            return Enumerable.Range(0, (int)size / itemSize)
                .Count(index => Marshal.PtrToStructure<ProcessorInformation>(buffer + (index * itemSize)).Relationship == CoreRelationship);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll")]
    private static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint length);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorInformation
    {
        public UIntPtr Mask;
        public int Relationship;
        public ulong Reserved1;
        public ulong Reserved2;
    }
}
