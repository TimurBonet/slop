using Microsoft.Win32;
using Slop.Core.Common;

namespace Slop.Core.Hardware;

/// <summary>
/// AMD and Intel cards: the size comes from the registry, the load from Windows performance counters.
/// </summary>
internal sealed class WindowsGpuReader : IDisposable
{
    private const string DisplayAdapters = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>Built-in graphics report a small slice of RAM as their own memory; models do not fit there.</summary>
    private const long SmallestUsefulVram = 3 * Bytes.Gibibyte;

    private readonly (string Name, long Vram)[] _adapters = ReadAdapters();
    private readonly PerformanceCounterQuery _memory = new(@"\GPU Adapter Memory(*)\Dedicated Usage");
    private readonly PerformanceCounterQuery _load = new(@"\GPU Engine(*)\Utilization Percentage");

    public IReadOnlyList<GpuSnapshot> Read()
    {
        if (_adapters.Length == 0)
        {
            return [];
        }

        // Counters are not tied to adapter names, so the largest card stands for all of them.
        var (name, vram) = _adapters.MaxBy(adapter => adapter.Vram);
        var used = Math.Min(vram, (long)_memory.ReadSum());
        return [new GpuSnapshot(name, vram, used, Math.Min(100, _load.ReadSum()), 0)];
    }

    public void Dispose()
    {
        _memory.Dispose();
        _load.Dispose();
    }

    private static (string Name, long Vram)[] ReadAdapters()
    {
        using var root = Registry.LocalMachine.OpenSubKey(DisplayAdapters);
        if (root == null)
        {
            return [];
        }

        var adapters = new List<(string Name, long Vram)>();
        foreach (var keyName in root.GetSubKeyNames().Where(name => name.StartsWith('0')))
        {
            using var key = root.OpenSubKey(keyName);
            var vram = key?.GetValue("HardwareInformation.qwMemorySize") as long? ?? 0;
            if (vram >= SmallestUsefulVram)
            {
                adapters.Add((key?.GetValue("DriverDesc") as string ?? "Видеокарта", vram));
            }
        }

        return adapters.ToArray();
    }
}
