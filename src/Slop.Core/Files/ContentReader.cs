using Slop.Core.Common;
using Slop.Core.Speech;

namespace Slop.Core.Files;

/// <summary>Turns any supported file into text and pictures for a model.</summary>
public sealed class ContentReader : IDisposable
{
    private const long MaxFileBytes = 200 * Bytes.Mebibyte;
    private const int DeleteAttempts = 15;
    private static readonly TimeSpan DeletePause = TimeSpan.FromMilliseconds(200);

    private readonly WorkerProcess _worker;
    private readonly string _dataFolder;
    private readonly DirectoryInfo _temporaryFolder;
    private readonly ActivityLog _log;

    /// <summary>One recording at a time: each takes the whole video card or all processor cores.</summary>
    private readonly SemaphoreSlim _recordings = new(1, 1);

    /// <param name="programPath">This program: started again with <see cref="FileWorker.Argument"/>.</param>
    public ContentReader(string programPath, string dataFolder, ActivityLog log)
    {
        _worker = new WorkerProcess(programPath);
        _dataFolder = dataFolder;
        _temporaryFolder = new DirectoryInfo(Path.Combine(dataFolder, "temp"));
        _log = log;
        if (_temporaryFolder.Exists)
        {
            // Left when the app was closed in the middle of reading.
            TryDelete(_temporaryFolder, isLastAttempt: true);
        }
    }

    public void Dispose()
    {
        _worker.Dispose();
        _recordings.Dispose();
    }

    internal async Task<FileContent> ReadAsync(
        string path,
        string name,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        var kind = FileKinds.Of(name);
        if (kind == FileKind.Audio || kind == FileKind.Video)
        {
            await _recordings.WaitAsync(cancellationToken);
            try
            {
                return await ReadInWorkerAsync(path, name, progress, cancellationToken);
            }
            finally
            {
                _recordings.Release();
            }
        }

        if (new FileInfo(path).Length > MaxFileBytes)
        {
            throw new UserException($"«{name}»: файл больше {Bytes.Format(MaxFileBytes)}.");
        }

        var isPdf = Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        return isPdf || kind == FileKind.Image
            ? await ReadInWorkerAsync(path, name, progress, cancellationToken)
            : new FileContent(DocumentReader.ReadText(name, await SharedFile.ReadAsync(path, cancellationToken)), "", []);
    }

    private async Task<FileContent> ReadInWorkerAsync(
        string path,
        string name,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        // The helper may be stopped at any moment, so its temporary files are deleted here.
        var temporaryFolder = _temporaryFolder.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        try
        {
            var last = new FileMessage();
            void Receive(FileMessage message)
            {
                if (message.Progress != null)
                {
                    progress.Report(message.Progress);
                }
                else
                {
                    last = message;
                }
            }

            string[] arguments = [FileWorker.Argument, path, name, _dataFolder, temporaryFolder.FullName];
            var exitCode = await _worker.RunAsync<FileMessage>(arguments, Receive, cancellationToken);
            if (exitCode != 0)
            {
                _log.Add(ActivityLog.Info, $"Чтение «{name}» завершилось с кодом {exitCode}");
            }

            if (last.NeedsSpeechModel)
            {
                throw new SpeechModelMissingException(name);
            }

            // The answer counts even if the codec failed later, while closing.
            return last.Content ?? throw new UserException(last.Error.Length > 0 ? last.Error : $"«{name}»: прочитать файл не удалось.");
        }
        finally
        {
            await DeleteAsync(temporaryFolder);
        }
    }

    /// <summary>After cancelling, Windows keeps the files of the stopped helper busy for a moment.</summary>
    private async Task DeleteAsync(DirectoryInfo folder)
    {
        var attempt = 1;
        while (!TryDelete(folder, isLastAttempt: attempt == DeleteAttempts) && attempt < DeleteAttempts)
        {
            attempt++;
            await Task.Delay(DeletePause);
        }
    }

    private bool TryDelete(DirectoryInfo folder, bool isLastAttempt)
    {
        try
        {
            folder.Delete(recursive: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            if (isLastAttempt)
            {
                _log.Add(ActivityLog.Info, "Временная папка осталась: " + exception.Message);
            }

            return false;
        }
    }
}
