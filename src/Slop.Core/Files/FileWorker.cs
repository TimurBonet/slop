using System.Text.Json;
using Slop.Core.Common;
using Slop.Core.Speech;

namespace Slop.Core.Files;

/// <summary>A line of the helper output: either progress, or one of the possible results.</summary>
internal sealed record FileMessage
{
    public ReadProgress? Progress { get; init; }
    public FileContent? Content { get; init; }
    public string Error { get; init; } = "";
    public bool NeedsSpeechModel { get; init; }
}

/// <summary>The helper process that reads one file with the codecs of Windows.</summary>
public static class FileWorker
{
    public const string Argument = "--read-file";

    /// <param name="arguments">Path of the file, its name, the data folder of the app and a folder for temporary files.</param>
    public static async Task<int> RunAsync(string[] arguments)
    {
        var (path, name, dataFolder, temporaryFolder) = (arguments[0], arguments[1], arguments[2], arguments[3]);
        await using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        void Send(FileMessage message) => output.WriteLine(JsonSerializer.Serialize(message, Json.App));

        var log = new ActivityLog();
        using var http = new HttpClient();
        using var speech = new SpeechReader(new SpeechModelStore(http, dataFolder, log), Environment.ProcessPath ?? "", temporaryFolder);
        var progress = new DirectProgress<ReadProgress>(state => Send(new FileMessage { Progress = state }));
        try
        {
            Send(new FileMessage { Content = await new MediaReader(speech).ReadAsync(path, name, progress, CancellationToken.None) });
            return 0;
        }
        catch (SpeechModelMissingException)
        {
            Send(new FileMessage { NeedsSpeechModel = true });
            return 0;
        }
        catch (UserException exception)
        {
            Send(new FileMessage { Error = exception.Message });
            return 0;
        }
        catch (Exception exception)
        {
            Send(new FileMessage { Error = $"«{name}»: прочитать файл не удалось. {exception.Message}" });
            return 1;
        }
    }
}
