using System.Text.Json;
using Slop.Core.Common;
using Slop.Core.Fit;

namespace Slop.Core.Tests;

[TestClass]
public class MemoryEstimatorTests
{
    private const string Llama = """
        {"general.architecture":"llama","llama.block_count":28,"llama.embedding_length":3072,"llama.attention.head_count":24,
         "llama.attention.head_count_kv":8,"llama.attention.key_length":128,"llama.attention.value_length":128,"llama.context_length":131072}
        """;

    private const string Qwen = """
        {"general.architecture":"qwen2","qwen2.block_count":48,"qwen2.embedding_length":5120,"qwen2.attention.head_count":40,
         "qwen2.attention.head_count_kv":8,"qwen2.context_length":32768}
        """;

    private const string DeepSeek = """
        {"general.architecture":"deepseek2","deepseek2.block_count":27,"deepseek2.embedding_length":2048,"deepseek2.attention.head_count":16,
         "deepseek2.attention.head_count_kv":16,"deepseek2.attention.key_length":192,"deepseek2.attention.value_length":128,"deepseek2.context_length":163840}
        """;

    /// <summary>Real sizes from "ollama ps" (Ollama 0.40, RTX 5060 Ti).</summary>
    [TestMethod]
    [DataRow(Llama, 2019393189L, 4096, 2436)]
    [DataRow(Llama, 2019393189L, 16384, 3874)]
    [DataRow(Llama, 2019393189L, 65536, 9606)]
    [DataRow(Qwen, 8988124298L, 4096, 9031)]
    [DataRow(Qwen, 8988124298L, 16384, 11347)]
    [DataRow(DeepSeek, 8905126121L, 4096, 9656)]
    [DataRow(DeepSeek, 8905126121L, 16384, 13368)]
    public void Estimate_IsCloseToRealUse(string modelInfo, long weights, int numCtx, int realMebibytes)
    {
        var architecture = Parse(modelInfo, weights);

        var estimate = MemoryEstimator.Estimate(architecture, numCtx, KvCacheType.F16, null);

        var ratio = (double)estimate.TotalBytes / (realMebibytes * Bytes.Mebibyte);
        Assert.IsInRange(0.99, 1.08, ratio);
    }

    [TestMethod]
    public void Estimate_MeasurementBelowModelSize_IsIgnored()
    {
        var architecture = Parse(Llama, 2019393189L);
        var measurement = new MemoryMeasurement(16384, 700 * Bytes.Mebibyte, KvCacheType.F16);

        var estimate = MemoryEstimator.Estimate(architecture, 16384, KvCacheType.F16, measurement);

        Assert.AreEqual(MemoryEstimator.Estimate(architecture, 16384, KvCacheType.F16, null), estimate);
    }

    [TestMethod]
    public void Estimate_WithMeasurement_ReturnsMeasuredValueForSameContext()
    {
        var architecture = Parse(Llama, 2019393189L);
        var measurement = new MemoryMeasurement(16384, 3874 * Bytes.Mebibyte, KvCacheType.F16);

        var estimate = MemoryEstimator.Estimate(architecture, 16384, KvCacheType.F16, measurement);

        Assert.AreEqual(measurement.TotalBytes, estimate.TotalBytes);
    }

    [TestMethod]
    public void Estimate_QuantizedCache_TakesAboutHalf()
    {
        var architecture = Parse(Llama, 2019393189L);

        var full = MemoryEstimator.Estimate(architecture, 32768, KvCacheType.F16, null).KvBytes;
        var compact = MemoryEstimator.Estimate(architecture, 32768, KvCacheType.Q8, null).KvBytes;

        Assert.AreEqual(0.53, (double)compact / full, 0.01);
    }

    [TestMethod]
    public void Architecture_SlidingWindowMask_LimitsMaskedLayers()
    {
        var architecture = Parse("""
            {"general.architecture":"gemma4","gemma4.block_count":3,"gemma4.embedding_length":2560,"gemma4.attention.head_count":8,
             "gemma4.attention.head_count_kv":2,"gemma4.attention.key_length":512,"gemma4.attention.value_length":512,
             "gemma4.attention.key_length_swa":256,"gemma4.attention.value_length_swa":256,"gemma4.attention.sliding_window":512,
             "gemma4.attention.sliding_window_pattern":[true,false,true],"gemma4.attention.shared_kv_layers":1}
            """, 1);

        CollectionAssert.AreEqual(
            new[] { new LayerCache(1024, 512), new LayerCache(2048, LayerCache.WholeContext), new LayerCache(0, 512) },
            architecture.Layers.ToArray());
    }

    [TestMethod]
    public void Architecture_HybridModel_CountsOnlyAttentionLayers()
    {
        var architecture = Parse("""
            {"general.architecture":"qwen35","qwen35.block_count":4,"qwen35.embedding_length":4096,"qwen35.attention.head_count":16,
             "qwen35.attention.head_count_kv":4,"qwen35.attention.key_length":256,"qwen35.attention.value_length":256,
             "qwen35.attention.recurrent_layers":[true,true,true,false]}
            """, 1);

        Assert.AreEqual(1, architecture.Layers.Count(layer => layer.ValuesPerToken > 0));
    }

    [TestMethod]
    public void Architecture_WithoutDescription_StillGivesEstimate()
    {
        var architecture = ModelArchitecture.FromMetadata(new Dictionary<string, object>(), 4 * Bytes.Gibibyte);

        var estimate = MemoryEstimator.Estimate(architecture, 8192, KvCacheType.F16, null);

        Assert.IsFalse(architecture.IsKnown);
        Assert.IsGreaterThan(5 * Bytes.Gibibyte, estimate.TotalBytes);
    }

    private static ModelArchitecture Parse(string json, long weights)
    {
        using var document = JsonDocument.Parse(json);
        return ModelArchitecture.FromModelInfo(document.RootElement.Clone(), weights);
    }
}
