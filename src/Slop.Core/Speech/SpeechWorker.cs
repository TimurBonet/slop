using System.Text.Json;
using Slop.Core.Common;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Slop.Core.Speech;

/// <summary>A recognized phrase, one per line of the worker output.</summary>
internal sealed record SpeechPhrase(double Start, double End, string Text);

/// <summary>
/// Recognizes speech in a process of its own: a video driver problem ends only this process, not the app,
/// and the memory is returned as soon as the work is done.
/// </summary>
public static class SpeechWorker
{
    public const string Argument = "--recognize-speech";
    internal const string UseGpu = "gpu";
    internal const string UseCpu = "cpu";

    /// <param name="arguments">Model file, sound file, "gpu" or "cpu".</param>
    public static async Task<int> RunAsync(string[] arguments)
    {
        RuntimeOptions.RuntimeLibraryOrder = arguments[2] == UseGpu ? [RuntimeLibrary.Vulkan] : [RuntimeLibrary.Cpu];
        await using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        using var factory = WhisperFactory.FromPath(arguments[0]);
        using var processor = factory.CreateBuilder()
            .WithLanguage("auto")
            .WithThreads(Math.Max(1, Environment.ProcessorCount / 2))
            .Build();
        await using var sound = File.OpenRead(arguments[1]);
        await foreach (var segment in processor.ProcessAsync(sound))
        {
            var phrase = new SpeechPhrase(segment.Start.TotalSeconds, segment.End.TotalSeconds, segment.Text.Trim());
            await output.WriteLineAsync(JsonSerializer.Serialize(phrase, Json.App));
        }

        return 0;
    }
}
