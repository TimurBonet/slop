using System.Text;

namespace Slop.Core.Catalog;

/// <summary>
/// Reads model parameters from the start of a GGUF file. Reading stops at the tokenizer:
/// everything needed to estimate memory comes before it, so 256 KB of a remote file is enough.
/// </summary>
public static class GgufReader
{
    private const uint Magic = 0x46554747; // "GGUF"
    private const int MaxStringLength = 1 << 20;
    private const ulong MaxArrayLength = 100_000;

    public static IReadOnlyDictionary<string, object> ReadMetadata(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var metadata = new Dictionary<string, object>();
        if (reader.ReadUInt32() != Magic)
        {
            throw new InvalidDataException("Это не файл GGUF.");
        }

        _ = reader.ReadUInt32(); // version
        _ = reader.ReadUInt64(); // tensor count
        var count = reader.ReadUInt64();
        try
        {
            for (var index = 0UL; index < count; index++)
            {
                var key = ReadString(reader);
                var type = (ValueType)reader.ReadUInt32();
                if (key.StartsWith("tokenizer.", StringComparison.Ordinal) && type == ValueType.Array)
                {
                    break;
                }

                metadata[key] = ReadValue(reader, type);
            }
        }
        catch (EndOfStreamException)
        {
            // Only the start of a remote file was downloaded: what has been read is still valid.
        }

        return metadata;
    }

    private static object ReadValue(BinaryReader reader, ValueType type) => type switch
    {
        ValueType.UInt8 => (double)reader.ReadByte(),
        ValueType.Int8 => (double)reader.ReadSByte(),
        ValueType.UInt16 => (double)reader.ReadUInt16(),
        ValueType.Int16 => (double)reader.ReadInt16(),
        ValueType.UInt32 => (double)reader.ReadUInt32(),
        ValueType.Int32 => (double)reader.ReadInt32(),
        ValueType.Float32 => (double)reader.ReadSingle(),
        ValueType.Bool => reader.ReadByte() != 0 ? 1.0 : 0.0,
        ValueType.String => ReadString(reader),
        ValueType.Array => ReadArray(reader),
        ValueType.UInt64 => (double)reader.ReadUInt64(),
        ValueType.Int64 => (double)reader.ReadInt64(),
        ValueType.Float64 => reader.ReadDouble(),
        _ => throw new InvalidDataException($"Неизвестный тип значения GGUF: {type}."),
    };

    private static object ReadArray(BinaryReader reader)
    {
        var type = (ValueType)reader.ReadUInt32();
        var length = reader.ReadUInt64();
        if (length > MaxArrayLength)
        {
            throw new InvalidDataException("Слишком длинный массив в метаданных GGUF.");
        }

        var values = new List<double>();
        for (var index = 0UL; index < length; index++)
        {
            var value = ReadValue(reader, type);
            if (value is double number)
            {
                values.Add(number);
            }
        }

        return values.ToArray();
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt64();
        if (length > MaxStringLength)
        {
            throw new InvalidDataException("Слишком длинная строка в метаданных GGUF.");
        }

        var bytes = reader.ReadBytes((int)length);
        return bytes.Length == (int)length
            ? Encoding.UTF8.GetString(bytes)
            : throw new EndOfStreamException();
    }

    private enum ValueType : uint
    {
        UInt8 = 0,
        Int8 = 1,
        UInt16 = 2,
        Int16 = 3,
        UInt32 = 4,
        Int32 = 5,
        Float32 = 6,
        Bool = 7,
        String = 8,
        Array = 9,
        UInt64 = 10,
        Int64 = 11,
        Float64 = 12,
    }
}
