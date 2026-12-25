using Slop.Core.Common;

namespace Slop.Core.Fit;

/// <summary>Real memory use of a loaded model as reported by Ollama.</summary>
public sealed record MemoryMeasurement(int NumCtx, long TotalBytes, KvCacheType KvCacheType);

public sealed record MemoryEstimate(long WeightsBytes, long KvBytes, long OverheadBytes)
{
    public long TotalBytes => WeightsBytes + KvBytes + OverheadBytes;
}

/// <summary>
/// Predicts memory: weights + context cache + working buffers.
/// The margins come from comparing with "ollama ps" for llama3.2 3B, qwen2.5-coder 14B and
/// deepseek-coder-v2 16B at 4K-64K: the estimate was 0-7% above the real value.
/// </summary>
public static class MemoryEstimator
{
    private const long BaseOverheadBytes = 200 * Bytes.Mebibyte;
    private const long VisionOverheadBytes = 500 * Bytes.Mebibyte;
    private const double KvMargin = 1.08;

    /// <summary>
    /// For models that see images Ollama may report a third of what they take:
    /// 0.7 GiB instead of 2.2 GiB was seen for qwen3.5:0.8b. Such numbers are not used.
    /// </summary>
    private const double SmallestPlausibleShare = 0.85;

    /// <summary>Windowed layers also keep the batch that is being processed.</summary>
    private const int WindowBatch = 512;

    /// <summary>For models without a description: bytes per token for 1 GB of weights.</summary>
    private const double UnknownKvBytesPerToken = 75 * 1024;

    public static MemoryEstimate Estimate(
        ModelArchitecture architecture,
        int numCtx,
        KvCacheType kvCacheType,
        MemoryMeasurement? measurement)
    {
        var kvBytes = KvBytes(architecture, numCtx, kvCacheType);
        var overhead = BaseOverheadBytes + (architecture.HasVision ? VisionOverheadBytes : 0);
        var estimate = new MemoryEstimate(architecture.WeightsBytes, kvBytes, overhead);
        if (measurement == null || measurement.KvCacheType != kvCacheType)
        {
            return estimate;
        }

        var measuredKvBytes = KvBytes(architecture, measurement.NumCtx, kvCacheType);
        if (measurement.TotalBytes < SmallestPlausibleShare * (architecture.WeightsBytes + measuredKvBytes))
        {
            return estimate;
        }

        // Shift the formula so that it matches the point that was really measured.
        var total = measurement.TotalBytes + kvBytes - measuredKvBytes;
        var measuredOverhead = Math.Max(0, total - architecture.WeightsBytes - kvBytes);
        return estimate with
        {
            WeightsBytes = total - kvBytes - measuredOverhead,
            OverheadBytes = measuredOverhead,
        };
    }

    private static long KvBytes(ModelArchitecture architecture, int numCtx, KvCacheType kvCacheType)
    {
        var typeFactor = kvCacheType.BytesPerValue();
        if (!architecture.IsKnown)
        {
            var weightsGib = (double)architecture.WeightsBytes / Bytes.Gibibyte;
            var bytesPerToken = UnknownKvBytesPerToken * Math.Sqrt(weightsGib);
            return (long)(bytesPerToken * numCtx * typeFactor / KvCacheType.F16.BytesPerValue());
        }

        var values = architecture.Layers.Sum(layer => layer.ValuesPerToken * CachedTokens(layer, numCtx));
        return (long)(values * typeFactor * KvMargin);
    }

    private static int CachedTokens(LayerCache layer, int numCtx) =>
        layer.Window == LayerCache.WholeContext ? numCtx : Math.Min(numCtx, layer.Window + WindowBatch);
}
