using System.Text;
using Slop.Core.Common;
using Slop.Core.Files;

namespace Slop.Core.Speech;

/// <summary>Turns a recording into text with time marks.</summary>
/// <param name="programPath">This program: started again with <see cref="SpeechWorker.Argument"/>.</param>
/// <param name="temporaryFolder">Place for the extracted sound.</param>
internal sealed class SpeechReader(SpeechModelStore models, string programPath, string temporaryFolder) : IDisposable
{
    private const int WavHeaderBytes = 44;
    private const double WavBytesPerSecond = 32000;

    /// <summary>A mark for every phrase would take too many tokens.</summary>
    private const double SecondsBetweenMarks = 30;

    private readonly WorkerProcess _worker = new(programPath);

    public void Dispose() => _worker.Dispose();

    /// <returns>Speech as text; empty when the recording has no sound or no speech.</returns>
    public async Task<string> ReadAsync(string path, IProgress<ReadProgress> progress, CancellationToken cancellationToken)
    {
        progress.Report(new ReadProgress("Извлекаю звук", ReadProgress.UnknownPercent));
        var soundPath = Path.Combine(temporaryFolder, "sound.wav");
        if (!await MediaFile.SaveSoundAsync(path, soundPath, cancellationToken))
        {
            return "";
        }

        var model = models.FindInstalled();
        if (model.Length == 0)
        {
            throw new SpeechModelMissingException(Path.GetFileName(path));
        }

        var phrases = await RecognizeAsync(model, soundPath, SpeechWorker.UseGpu, progress, cancellationToken)
            ?? await RecognizeAsync(model, soundPath, SpeechWorker.UseCpu, progress, cancellationToken)
            ?? throw new UserException($"«{Path.GetFileName(path)}»: распознать речь не удалось.");
        return Join(phrases);
    }

    internal static string Join(IReadOnlyList<SpeechPhrase> phrases)
    {
        var text = new StringBuilder();
        var lastMark = double.NegativeInfinity;
        foreach (var phrase in phrases.Where(phrase => phrase.Text.Length > 0))
        {
            if (phrase.Start - lastMark >= SecondsBetweenMarks)
            {
                text.Append(text.Length > 0 ? "\n" : "").Append($"[{MediaFile.FormatTime(TimeSpan.FromSeconds(phrase.Start))}]");
                lastMark = phrase.Start;
            }

            text.Append(' ').Append(phrase.Text);
        }

        return text.ToString();
    }

    /// <returns>Null when the worker failed, for example without a suitable video card.</returns>
    private async Task<IReadOnlyList<SpeechPhrase>?> RecognizeAsync(
        string model,
        string soundPath,
        string device,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        progress.Report(new ReadProgress("Распознаю речь", 0));
        var totalSeconds = Math.Max(1, (new FileInfo(soundPath).Length - WavHeaderBytes) / WavBytesPerSecond);
        var phrases = new List<SpeechPhrase>();
        void Receive(SpeechPhrase phrase)
        {
            phrases.Add(phrase);
            progress.Report(new ReadProgress("Распознаю речь", Math.Min(100, 100 * phrase.End / totalSeconds)));
        }

        var exitCode = await _worker.RunAsync<SpeechPhrase>([SpeechWorker.Argument, model, soundPath, device], Receive, cancellationToken);
        return exitCode == 0 ? phrases : null;
    }
}
