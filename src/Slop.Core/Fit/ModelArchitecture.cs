using System.Text.Json;

namespace Slop.Core.Fit;

/// <summary>Model parameters that decide how much memory it needs.</summary>
public sealed record ModelArchitecture
{
    public const int UnknownContext = 32768;

    private static readonly Dictionary<string, int> KnownWindowPatterns = new()
    {
        // Every N-th layer sees the whole context, the others only a sliding window.
        ["gemma2"] = 2,
        ["gemma3"] = 6,
        ["gpt-oss"] = 2,
        ["gptoss"] = 2,
        ["cohere2"] = 4,
    };

    public long WeightsBytes { get; init; }

    public int MaxContext { get; init; } = UnknownContext;

    public int LayerCount { get; init; }

    /// <summary>One entry per layer. Empty when the model did not describe itself.</summary>
    public IReadOnlyList<LayerCache> Layers { get; init; } = [];

    public bool HasVision { get; init; }

    public bool IsKnown => Layers.Count > 0;

    public static ModelArchitecture FromModelInfo(JsonElement modelInfo, long weightsBytes)
    {
        var metadata = new Dictionary<string, object>();
        if (modelInfo.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in modelInfo.EnumerateObject())
            {
                AddJsonValue(metadata, property);
            }
        }

        return FromMetadata(metadata, weightsBytes);
    }

    public static ModelArchitecture FromMetadata(IReadOnlyDictionary<string, object> metadata, long weightsBytes)
    {
        var name = metadata.GetValueOrDefault("general.architecture", "") as string ?? "";
        var reader = new MetadataReader(metadata, name);
        var layerCount = (int)reader.Number("block_count", 0);
        var headCount = reader.PerLayer("attention.head_count", 0, layerCount);
        var embedding = reader.Number("embedding_length", 0);
        var maxContext = (int)reader.Number("context_length", UnknownContext);
        var architecture = new ModelArchitecture
        {
            WeightsBytes = weightsBytes,
            MaxContext = maxContext,
            LayerCount = layerCount,
            HasVision = reader.Has("vision.block_count"),
        };
        if (layerCount == 0 || embedding == 0 || headCount.All(heads => heads == 0))
        {
            return architecture;
        }

        var defaultHeadSize = embedding / headCount.Max();
        var keyValueHeads = reader.PerLayer("attention.head_count_kv", headCount.Max(), layerCount);
        var keyLength = reader.Number("attention.key_length", defaultHeadSize);
        var valueLength = reader.Number("attention.value_length", defaultHeadSize);
        var windowKeyLength = reader.Number("attention.key_length_swa", keyLength);
        var windowValueLength = reader.Number("attention.value_length_swa", valueLength);
        var window = (int)reader.Number("attention.sliding_window", 0);
        var isWindowed = WindowedLayers(reader, name, window, layerCount);
        var isStateful = StatefulLayers(reader, layerCount);

        // The last layers of some models reuse the cache of earlier ones.
        var ownCacheLayers = layerCount - (int)reader.Number("attention.shared_kv_layers", 0);
        var layers = new LayerCache[layerCount];
        for (var index = 0; index < layerCount; index++)
        {
            var hasOwnCache = index < ownCacheLayers && !isStateful[index];
            var valuesPerToken = isWindowed[index]
                ? keyValueHeads[index] * (windowKeyLength + windowValueLength)
                : keyValueHeads[index] * (keyLength + valueLength);
            layers[index] = new LayerCache(
                hasOwnCache ? valuesPerToken : 0,
                isWindowed[index] ? window : LayerCache.WholeContext);
        }

        return architecture with { Layers = layers };
    }

    private static bool[] WindowedLayers(MetadataReader reader, string architecture, int window, int layerCount)
    {
        var result = new bool[layerCount];
        if (window == 0)
        {
            return result;
        }

        var mask = reader.Array("attention.sliding_window_pattern");
        if (mask.Length == layerCount)
        {
            return mask.Select(value => value != 0).ToArray();
        }

        var pattern = (int)reader.Number("attention.sliding_window_pattern", KnownWindowPatterns.GetValueOrDefault(architecture, 0));
        if (pattern > 0)
        {
            for (var index = 0; index < layerCount; index++)
            {
                result[index] = (index + 1) % pattern != 0;
            }
        }

        return result;
    }

    /// <summary>
    /// In hybrid models most layers keep a small fixed state instead of a cache that grows with the context.
    /// </summary>
    private static bool[] StatefulLayers(MetadataReader reader, int layerCount)
    {
        var mask = reader.Array("attention.recurrent_layers");
        if (mask.Length == layerCount)
        {
            return mask.Select(value => value != 0).ToArray();
        }

        var interval = (int)reader.Number("full_attention_interval", 1);
        return Enumerable.Range(1, layerCount)
            .Select(number => interval > 1 && number % interval != 0)
            .ToArray();
    }

    private static void AddJsonValue(Dictionary<string, object> metadata, JsonProperty property)
    {
        switch (property.Value.ValueKind)
        {
            case JsonValueKind.Number:
                metadata[property.Name] = property.Value.GetDouble();
                break;
            case JsonValueKind.String:
                metadata[property.Name] = property.Value.GetString() ?? "";
                break;
            case JsonValueKind.True:
                metadata[property.Name] = 1.0;
                break;
            case JsonValueKind.False:
                metadata[property.Name] = 0.0;
                break;
            case JsonValueKind.Array:
                metadata[property.Name] = property.Value.EnumerateArray().SelectMany(ToNumber).ToArray();
                break;
        }
    }

    private static IEnumerable<double> ToNumber(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                yield return element.GetDouble();
                break;
            case JsonValueKind.True:
                yield return 1;
                break;
            case JsonValueKind.False:
                yield return 0;
                break;
        }
    }

    private sealed class MetadataReader(IReadOnlyDictionary<string, object> metadata, string architecture)
    {
        public bool Has(string key) => metadata.ContainsKey(FullKey(key));

        public double Number(string key, double fallback) =>
            metadata.TryGetValue(FullKey(key), out var value) && value is double number ? number : fallback;

        public double[] Array(string key) =>
            metadata.TryGetValue(FullKey(key), out var value) && value is double[] numbers ? numbers : [];

        public double[] PerLayer(string key, double fallback, int layerCount)
        {
            var values = Array(key);
            return values.Length == layerCount
                ? values
                : Enumerable.Repeat(Number(key, fallback), layerCount).ToArray();
        }

        private string FullKey(string key) => $"{architecture}.{key}";
    }
}

/// <summary>Context cache of one layer.</summary>
/// <param name="ValuesPerToken">Numbers stored for every token; 0 when the layer has no cache of its own.</param>
/// <param name="Window">How many tokens the layer remembers, or <see cref="WholeContext"/>.</param>
public readonly record struct LayerCache(double ValuesPerToken, int Window)
{
    public const int WholeContext = 0;
}
