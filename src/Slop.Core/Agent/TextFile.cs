using System.Text;

namespace Slop.Core.Agent;

/// <summary>A text file together with its encoding and line endings, so that edits keep both.</summary>
public sealed record TextFile(string Text, Encoding Encoding)
{
    private const int ProbeLength = 8000;
    private const int Windows1251 = 1251;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static TextFile()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public bool UsesWindowsLineEndings =>
        Text.Contains("\r\n", StringComparison.Ordinal)
        && !Text.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n');

    public static TextFile Read(string path) => Decode(File.ReadAllBytes(path));

    public static bool IsBinary(ReadOnlySpan<byte> bytes) =>
        !HasUtf16Mark(bytes) && bytes[..Math.Min(bytes.Length, ProbeLength)].Contains((byte)0);

    public static TextFile Decode(byte[] bytes)
    {
        if (IsBinary(bytes))
        {
            throw new InvalidDataException("Not a text file.");
        }

        if (HasUtf16Mark(bytes))
        {
            Encoding encoding = bytes[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
            return new TextFile(encoding.GetString(bytes, 2, bytes.Length - 2), encoding);
        }

        var hasUtf8Mark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        if (hasUtf8Mark)
        {
            return new TextFile(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), Encoding.UTF8);
        }

        try
        {
            return new TextFile(StrictUtf8.GetString(bytes), StrictUtf8);
        }
        catch (DecoderFallbackException)
        {
            // Old Russian files are usually in this encoding.
            var encoding = Encoding.GetEncoding(Windows1251);
            return new TextFile(encoding.GetString(bytes), encoding);
        }
    }

    private static bool HasUtf16Mark(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(Encoding.Unicode.Preamble) || bytes.StartsWith(Encoding.BigEndianUnicode.Preamble);
}
