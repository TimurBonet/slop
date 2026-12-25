namespace Slop.Core.Fit;

/// <summary>How precisely the context is kept in memory. Smaller types give a longer context.</summary>
public enum KvCacheType
{
    F16,
    Q8,
    Q4,
}

public static class KvCacheTypeExtensions
{
    public static string ToOllamaName(this KvCacheType type) => type switch
    {
        KvCacheType.Q8 => "q8_0",
        KvCacheType.Q4 => "q4_0",
        _ => "f16",
    };

    /// <summary>Quantized types store blocks of 32 values: 34 bytes for q8_0 and 18 bytes for q4_0.</summary>
    public static double BytesPerValue(this KvCacheType type) => type switch
    {
        KvCacheType.Q8 => 34.0 / 32,
        KvCacheType.Q4 => 18.0 / 32,
        _ => 2,
    };
}
