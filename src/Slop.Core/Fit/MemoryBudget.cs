using Slop.Core.Common;
using Slop.Core.Hardware;

namespace Slop.Core.Fit;

/// <summary>Memory a model can take right now without disturbing Windows and other programs.</summary>
public sealed record MemoryBudget
{
    /// <summary>Left free on every card for the driver and window drawing.</summary>
    private const long VramReservePerGpu = 600 * Bytes.Mebibyte;

    private const long RamReserve = 2 * Bytes.Gibibyte;

    /// <summary>
    /// Windows sets aside more than the model itself takes on the card:
    /// 1.26 GiB more was measured with Ollama 0.40 and CUDA.
    /// </summary>
    private const long CommitOverhead = 3 * Bytes.Gibibyte / 2;

    public long VramTotal { get; init; }

    public long VramAvailable { get; init; }

    /// <summary>What would be available if only this app used the card.</summary>
    public long VramWhenIdle { get; init; }

    public long VramUsedByOthers { get; init; }

    public long RamTotal { get; init; }

    public long RamAvailable { get; init; }

    /// <summary>The largest model Windows would allow, even if the video card has room for more.</summary>
    public long CommitAvailable { get; init; }

    public long PageFileMaximum { get; init; }

    public bool HasGpu => VramTotal > 0;

    /// <summary>The largest model that can be kept on the video card.</summary>
    public long GpuRoom => HasGpu ? Math.Min(VramAvailable, CommitAvailable) : 0;

    /// <param name="loadedVram">Video memory of models already loaded: they are unloaded when a new one needs room.</param>
    /// <param name="loadedRam">The same for RAM.</param>
    public static MemoryBudget From(SystemSnapshot system, long loadedVram, long loadedRam)
    {
        var reserve = VramReservePerGpu * system.Gpus.Count;
        var total = system.Gpus.Sum(gpu => gpu.VramTotal);
        var used = system.Gpus.Sum(gpu => gpu.VramUsed);
        var loaded = loadedVram + loadedRam;
        var loadedCommit = loaded > 0 ? loaded + CommitOverhead : 0;
        return new MemoryBudget
        {
            VramTotal = total,
            VramAvailable = Math.Max(0, total - used + loadedVram - reserve),
            VramWhenIdle = Math.Max(0, total - reserve),
            VramUsedByOthers = Math.Max(0, used - loadedVram),
            RamTotal = system.RamTotal,
            RamAvailable = Math.Max(0, system.RamAvailable + loadedRam - RamReserve),
            CommitAvailable = Math.Max(0, system.CommitAvailable + loadedCommit - CommitOverhead),
            PageFileMaximum = system.PageFileMaximum,
        };
    }
}
