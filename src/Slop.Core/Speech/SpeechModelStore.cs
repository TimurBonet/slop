using System.Security.Cryptography;
using Slop.Core.Common;

namespace Slop.Core.Speech;

public sealed record SpeechModel(string Id, string Name, string Description, string FileName, long SizeBytes, string Sha256);

public sealed record SpeechModelState(SpeechModel Model, bool IsInstalled);

public sealed record SpeechDownloadProgress(string Id, long CompletedBytes, long TotalBytes);

/// <summary>Whisper models that turn speech into text on this computer. Downloaded only when the user agrees.</summary>
public sealed class SpeechModelStore(HttpClient http, string dataFolder, ActivityLog log)
{
    private const string Source = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";
    private const int BufferSize = 1 << 20;
    private const int ReportStep = 4 << 20;

    /// <summary>From the most accurate to the lightest: the first installed one is used.</summary>
    private static readonly SpeechModel[] Known =
    [
        new(
            "accurate",
            "Точная",
            "Меньше ошибок в именах и терминах. С видеокартой быстрая, без неё медленная",
            "ggml-large-v3-turbo-q5_0.bin",
            574041195,
            "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2"),
        new(
            "light",
            "Лёгкая",
            "Быстрее скачивается и работает на любом компьютере",
            "ggml-small-q5_1.bin",
            190085487,
            "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),
    ];

    private readonly string _folder = Path.Combine(dataFolder, "speech");

    public IReadOnlyList<SpeechModelState> List() =>
        Known.Select(model => new SpeechModelState(model, File.Exists(PathOf(model)))).ToArray();

    /// <returns>Path to the best downloaded model, or an empty string.</returns>
    public string FindInstalled()
    {
        var model = Known.FirstOrDefault(item => File.Exists(PathOf(item)));
        return model == null ? "" : PathOf(model);
    }

    public async Task DownloadAsync(string id, IProgress<SpeechDownloadProgress> progress, CancellationToken cancellationToken)
    {
        var model = Find(id);
        Directory.CreateDirectory(_folder);
        var temporaryPath = PathOf(model) + ".part";
        log.Add(ActivityLog.Command, "Скачивание " + Source + model.FileName);
        try
        {
            await DownloadAsync(model, temporaryPath, progress, cancellationToken);
            await using (var file = File.OpenRead(temporaryPath))
            {
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
                if (hash != model.Sha256)
                {
                    throw new UserException("Файл модели скачался с ошибкой. Попробуйте ещё раз.");
                }
            }

            File.Move(temporaryPath, PathOf(model), overwrite: true);
            log.Add(ActivityLog.Info, $"Модель распознавания речи «{model.Name}» скачана");
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public void Delete(string id) => File.Delete(PathOf(Find(id)));

    private async Task DownloadAsync(
        SpeechModel model,
        string path,
        IProgress<SpeechDownloadProgress> progress,
        CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(Source + model.FileName, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(path);
        var buffer = new byte[BufferSize];
        var completed = 0L;
        var reported = 0L;
        var read = await source.ReadAsync(buffer, cancellationToken);
        while (read > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            completed += read;
            if (completed - reported >= ReportStep)
            {
                progress.Report(new SpeechDownloadProgress(model.Id, completed, model.SizeBytes));
                reported = completed;
            }

            read = await source.ReadAsync(buffer, cancellationToken);
        }
    }

    private static SpeechModel Find(string id) =>
        Known.FirstOrDefault(model => model.Id == id) ?? throw new UserException("Такой модели распознавания речи нет.");

    private string PathOf(SpeechModel model) => Path.Combine(_folder, model.FileName);
}
