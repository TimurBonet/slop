using Slop.Core.Common;
using Slop.Core.Files;
using Slop.Core.Settings;

namespace Slop.Core.Knowledge;

/// <summary>
/// A folder with documents and notes shared by all models. What one model has saved, another one can find.
/// </summary>
public sealed class KnowledgeBase : IDisposable
{
    private const int MaxFiles = 20000;
    private const int Candidates = 60;
    private const int MaxFragments = 6;
    private const int MaxFragmentsPerFile = 4;
    private const int MaxTitleLength = 80;

    /// <summary>A question with this many words is answered only by fragments that share at least two of them.</summary>
    private const int LongQuestion = 3;

    /// <summary>New files are usually read faster; a long recording is found next time.</summary>
    private static readonly TimeSpan RefreshPatience = TimeSpan.FromSeconds(3);

    private readonly string _defaultFolder;
    private readonly SettingsStore _settings;
    private readonly ContentReader _reader;
    private readonly ActivityLog _log;
    private readonly KnowledgeIndex _index;
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _refreshLock = new();
    private Task _refresh = Task.CompletedTask;
    private volatile string _activity = "";

    public KnowledgeBase(string dataFolder, string defaultFolder, SettingsStore settings, ContentReader reader, ActivityLog log)
    {
        _defaultFolder = defaultFolder;
        _settings = settings;
        _reader = reader;
        _log = log;
        _index = new KnowledgeIndex(Path.Combine(dataFolder, "knowledge.db"));
    }

    /// <summary>Files were read again or the work on them goes on.</summary>
    public event Action? Changed;

    public string Folder
    {
        get
        {
            var chosen = _settings.Current.Preferences.KnowledgeFolder;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen.Length > 0 ? chosen : _defaultFolder));
        }
    }

    public KnowledgeState GetState() => new(
        Folder,
        _activity,
        _index.SizeBytes,
        _index.GetFiles().OrderBy(file => file.Path, StringComparer.CurrentCultureIgnoreCase).ToArray());

    /// <summary>Reads new and changed files in the background. Does nothing when it is already being done.</summary>
    /// <param name="retryErrors">Try again the files that could not be read.</param>
    public Task RefreshAsync(bool retryErrors)
    {
        lock (_refreshLock)
        {
            if (_refresh.IsCompleted)
            {
                _refresh = Task.Run(() => RefreshCoreAsync(retryErrors, _closing.Token));
            }

            return _refresh;
        }
    }

    /// <summary>Fragments that answer the question, the best first.</summary>
    public async Task<IReadOnlyList<KnowledgeFragment>> SearchAsync(string question, int maxTokens, CancellationToken cancellationToken)
    {
        await Task.WhenAny(RefreshAsync(retryErrors: false), Task.Delay(RefreshPatience, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        var terms = SearchTerms.From(question);
        if (terms.Count == 0)
        {
            return [];
        }

        var requiredTerms = terms.Count >= LongQuestion ? 2 : 1;
        var found = _index.Search(terms, Candidates).Where(fragment => CountTerms(fragment, terms) >= requiredTerms);
        var chosen = new List<KnowledgeFragment>();
        var tokens = 0;
        foreach (var fragment in found)
        {
            var size = TokenEstimator.Estimate(fragment.Text);
            var isAllowed = chosen.Count(item => item.File == fragment.File) < MaxFragmentsPerFile && tokens + size <= maxTokens;
            if (isAllowed)
            {
                chosen.Add(fragment);
                tokens += size;
            }

            if (chosen.Count == MaxFragments)
            {
                break;
            }
        }

        return chosen;
    }

    /// <summary>Text of a document as it is in the index.</summary>
    internal string ReadFile(string path) =>
        string.Join("\n\n", _index.ReadFile(path.Replace('/', Path.DirectorySeparatorChar)).Select(fragment =>
            fragment.Heading.Length > 0 ? $"## {fragment.Heading}\n{fragment.Text}" : fragment.Text));

    /// <summary>Saves a note under a new name, never replacing another file.</summary>
    /// <returns>Path inside the knowledge folder.</returns>
    public string SaveNote(string title, string text)
    {
        Directory.CreateDirectory(Folder);
        var name = NoteName(title);
        var path = FreePath(Path.Combine(Folder, name + ".md"));
        File.WriteAllText(path, $"# {title.Trim()}\n\n{text.Trim()}\n");
        _ = RefreshAsync(retryErrors: false);
        return Path.GetRelativePath(Folder, path);
    }

    /// <summary>Copies files into the folder; the originals stay where they are.</summary>
    public async Task AddFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Folder);
        foreach (var path in paths)
        {
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            await using var target = new FileStream(FreePath(Path.Combine(Folder, Path.GetFileName(path))), FileMode.CreateNew);
            await source.CopyToAsync(target, cancellationToken);
        }

        _ = RefreshAsync(retryErrors: false);
    }

    public void Dispose()
    {
        _closing.Cancel();
        try
        {
            _refresh.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Stopped in the middle; the rest is read at the next start.
        }

        _index.Dispose();
        _closing.Dispose();
    }

    internal static string NoteName(string title)
    {
        var line = title.ReplaceLineEndings("\n").Trim().Split('\n')[0];
        var name = string.Join(" ", line.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        name = (name.Length > MaxTitleLength ? name[..MaxTitleLength] : name).Trim('.', ' ');
        return name.Length > 0 ? name : "Заметка";
    }

    private static string FreePath(string path)
    {
        var free = path;
        var number = 2;
        while (File.Exists(free))
        {
            free = Path.Combine(
                Path.GetDirectoryName(path) ?? "",
                $"{Path.GetFileNameWithoutExtension(path)} ({number}){Path.GetExtension(path)}");
            number++;
        }

        return free;
    }

    private static int CountTerms(KnowledgeFragment fragment, IReadOnlyList<string> terms)
    {
        var text = SearchTerms.Normalize($"{fragment.File}\n{fragment.Heading}\n{fragment.Text}");
        return terms.Count(term => text.Contains(term, StringComparison.Ordinal));
    }

    private async Task RefreshCoreAsync(bool retryErrors, CancellationToken cancellationToken)
    {
        try
        {
            var folder = Folder;
            Directory.CreateDirectory(folder);
            _index.UseFolder(folder);
            var known = _index.GetFiles().ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
            var present = FindFiles(folder);
            foreach (var path in known.Keys.Where(path => !present.ContainsKey(path)))
            {
                _index.Remove(path);
            }

            var changed = present.Values.Where(file => !IsSame(file, known.GetValueOrDefault(file.Path), retryErrors)).ToArray();
            for (var number = 0; number < changed.Length; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Report($"Читаю {number + 1} из {changed.Length}: {changed[number].Path}");
                await ReadIntoIndexAsync(folder, changed[number], cancellationToken);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Add(ActivityLog.Error, "База знаний: " + exception.Message);
        }
        finally
        {
            Report("");
        }
    }

    private static bool IsSame(KnowledgeFile file, KnowledgeFile? known, bool retryErrors) =>
        known != null
        && known.SizeBytes == file.SizeBytes
        && known.ChangedAt == file.ChangedAt
        && !(retryErrors && known.Error.Length > 0);

    private async Task ReadIntoIndexAsync(string folder, KnowledgeFile file, CancellationToken cancellationToken)
    {
        try
        {
            var progress = new DirectProgress<ReadProgress>(state => ReportPart(file.Path, state));
            var content = await _reader.ReadAsync(Path.Combine(folder, file.Path), Path.GetFileName(file.Path), progress, cancellationToken);
            var fragments = TextSplitter.Split($"{content.Text}\n\n{content.PictureText}");
            _index.Replace(fragments.Count > 0 ? file : file with { Error = "Текста в файле нет." }, fragments);
        }
        catch (Exception exception) when (exception is UserException or IOException or UnauthorizedAccessException)
        {
            _index.Replace(file with { Error = exception.Message }, []);
        }
    }

    private static Dictionary<string, KnowledgeFile> FindFiles(string folder)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        return new DirectoryInfo(folder).EnumerateFiles("*", options)
            .Where(file => !file.Name.StartsWith("~$", StringComparison.Ordinal))
            .Take(MaxFiles)
            .Select(file => new KnowledgeFile(
                Path.GetRelativePath(folder, file.FullName),
                file.Length,
                new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                0,
                ""))
            .ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
    }

    private void ReportPart(string path, ReadProgress state) =>
        Report(state.Percent >= 0 ? $"{path}: {state.Stage.ToLowerInvariant()}, {state.Percent:0}%" : $"{path}: {state.Stage.ToLowerInvariant()}");

    private void Report(string activity)
    {
        _activity = activity;
        Changed?.Invoke();
    }
}
