using System.Runtime.InteropServices;
using Concentus;
using Concentus.Oggfile;

namespace Slop.Core.Files;

/// <summary>Voice messages of Telegram and WhatsApp. Windows has no codec for them until the user installs one.</summary>
internal static class OpusFile
{
    private const int HeaderLength = 64;
    private const int BytesPerSample = 2;
    private const int WavFormatLength = 16;
    private const short WavPcm = 1;

    /// <summary>The name does not tell: ".ogg" may hold sound of another format.</summary>
    public static bool IsMatch(string path)
    {
        using var file = SharedFile.Open(path);
        var header = new byte[HeaderLength];
        var length = file.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false);
        return header.AsSpan(0, length).IndexOf("OpusHead"u8) >= 0;
    }

    public static void SaveSound(string path, string wavPath, int sampleRate, CancellationToken cancellationToken)
    {
        using var file = SharedFile.Open(path);
        using var decoder = OpusCodecFactory.CreateDecoder(sampleRate, 1);
        var packets = new OpusOggReadStream(decoder, file);
        using var writer = new BinaryWriter(File.Create(wavPath));
        WriteHeader(writer, sampleRate, 0);
        var samples = 0;
        while (packets.HasNextPacket)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A damaged packet gives nothing; the rest of the message is still readable.
            var packet = packets.DecodeNextPacket() ?? [];
            writer.Write(MemoryMarshal.AsBytes(packet.AsSpan()));
            samples += packet.Length;
        }

        writer.Seek(0, SeekOrigin.Begin);
        WriteHeader(writer, sampleRate, samples * BytesPerSample);
    }

    private static void WriteHeader(BinaryWriter writer, int sampleRate, int dataLength)
    {
        const int LengthAfterRiff = 36;
        writer.Write("RIFF"u8);
        writer.Write(LengthAfterRiff + dataLength);
        writer.Write("WAVEfmt "u8);
        writer.Write(WavFormatLength);
        writer.Write(WavPcm);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * BytesPerSample);
        writer.Write((short)BytesPerSample);
        writer.Write((short)(BytesPerSample * 8));
        writer.Write("data"u8);
        writer.Write(dataLength);
    }
}
