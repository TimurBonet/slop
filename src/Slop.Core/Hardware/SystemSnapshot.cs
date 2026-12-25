namespace Slop.Core.Hardware;

public sealed record GpuSnapshot(string Name, long VramTotal, long VramUsed, double Load, double Temperature);

public sealed record SystemSnapshot
{
    public string CpuName { get; init; } = "";
    public int CpuCores { get; init; }
    public int CpuThreads { get; init; }
    public double CpuLoad { get; init; }
    public long RamTotal { get; init; }
    public long RamAvailable { get; init; }

    /// <summary>
    /// Memory Windows can still promise to programs: RAM plus the page file, including its possible growth.
    /// Video memory of a model is taken out of this limit too.
    /// </summary>
    public long CommitAvailable { get; init; }

    public long PageFileMaximum { get; init; }
    public IReadOnlyList<GpuSnapshot> Gpus { get; init; } = [];
    public string ModelsFolder { get; init; } = "";
    public long DiskTotal { get; init; }
    public long DiskFree { get; init; }
}
