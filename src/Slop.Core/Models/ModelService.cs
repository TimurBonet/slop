using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Catalog;
using Slop.Core.Common;
using Slop.Core.Fit;
using Slop.Core.Hardware;
using Slop.Core.Ollama;
using Slop.Core.Settings;

namespace Slop.Core.Models;

/// <summary>Everything about local models: list, switch on and off, download, import, memory fit.</summary>
public sealed class ModelService(
    OllamaClient client,
    OllamaServer server,
    RegistryClient registry,
    SystemMonitor monitor,
    SettingsStore settings,
    ActivityLog log)
{
    private const string NumCtx = "num_ctx";
    private const string NumGpu = "num_gpu";
    private const string UseMmap = "use_mmap";

    private readonly ConcurrentDictionary<string, ModelFacts> _facts = new();
    private readonly ConcurrentDictionary<string, bool> _loading = new();

    /// <summary>Models this app switched on, with the options used. Chat requests must repeat them exactly.</summary>
    private readonly ConcurrentDictionary<string, JsonObject> _loadedByApp = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    public event Action? Changed;

    public async Task<IReadOnlyList<ModelCard>> ListAsync(CancellationToken cancellationToken)
    {
        var installed = await client.ListModelsAsync(cancellationToken);
        var running = await client.ListRunningAsync(cancellationToken);
        var system = monitor.Read();
        var budget = BudgetFor(system, running);
        var cards = new List<ModelCard>();
        foreach (var model in installed)
        {
            var facts = await GetFactsAsync(model, cancellationToken);
            cards.Add(CreateCard(model, facts, running.FirstOrDefault(item => item.Name == model.Name), system, budget));
        }

        return cards;
    }

    /// <summary>Memory available to a model, counting what already loaded models would give back.</summary>
    public async Task<MemoryBudget> GetBudgetAsync(CancellationToken cancellationToken)
    {
        var version = await client.TryGetVersionAsync(cancellationToken);
        var running = version.Length > 0 ? await client.ListRunningAsync(cancellationToken) : [];
        return BudgetFor(monitor.Read(), running);
    }

    /// <summary>Checks a model that is not downloaded yet.</summary>
    public async Task<FitReport> EvaluateRemoteAsync(RemoteModel model, CancellationToken cancellationToken)
    {
        var budget = await GetBudgetAsync(cancellationToken);
        return FitAdvisor.Evaluate(
            model.Architecture,
            monitor.Read(),
            budget,
            settings.Current.Preferences.KvCacheType,
            ModelProfile.AutoContext,
            null,
            readsFromDisk: false);
    }

    /// <summary>
    /// The switch: starts the server if needed and puts the model into memory.
    /// Does nothing when the model is already there with the same context window.
    /// </summary>
    /// <returns>Options every chat request must repeat; otherwise Ollama loads the model again.</returns>
    public async Task<JsonObject> SwitchOnAsync(string name, CancellationToken cancellationToken)
    {
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            _loading[name] = true;
            Changed?.Invoke();
            await server.EnsureRunningAsync(cancellationToken);
            var model = await FindInstalledAsync(name, cancellationToken);
            var facts = await GetFactsAsync(model, cancellationToken);
            if (!facts.Capabilities.Contains("completion"))
            {
                throw new UserException($"«{name}» не ведёт диалог: это модель для поиска по тексту.");
            }

            var running = await client.ListRunningAsync(cancellationToken);
            var loaded = running.FirstOrDefault(item => item.Name == name);
            var options = loaded == null ? [] : OptionsInUse(name, loaded);
            if (options.Count == 0)
            {
                options = OptionsToLoad(name, facts, running);
                await LoadAsync(name, facts, options, running, cancellationToken);
            }

            settings.SaveLastModel(name);
            return options.DeepClone().AsObject();
        }
        finally
        {
            _loading.TryRemove(name, out _);
            _loadGate.Release();
            Changed?.Invoke();
        }
    }

    public async Task SwitchOffAsync(string name, CancellationToken cancellationToken)
    {
        log.Add(ActivityLog.Command, "ollama stop " + name);
        await client.UnloadAsync(name, cancellationToken);
        await WaitUntilUnloadedAsync(name, cancellationToken);
        _loadedByApp.TryRemove(name, out _);
        Changed?.Invoke();
    }

    /// <summary>Called on exit: frees the memory taken by models this app switched on.</summary>
    public async Task SwitchOffOwnAsync(CancellationToken cancellationToken)
    {
        foreach (var name in _loadedByApp.Keys)
        {
            await client.UnloadAsync(name, cancellationToken);
        }
    }

    public async Task DeleteAsync(string name, CancellationToken cancellationToken)
    {
        log.Add(ActivityLog.Command, "ollama rm " + name);
        await client.DeleteAsync(name, cancellationToken);
        _facts.TryRemove(name, out _);
        _loadedByApp.TryRemove(name, out _);
        Changed?.Invoke();
    }

    public async Task PullAsync(string name, Action<PullState> report, CancellationToken cancellationToken)
    {
        await server.EnsureRunningAsync(cancellationToken);
        var remote = await registry.InspectAsync(name, cancellationToken);
        var disk = monitor.Read();
        if (disk.DiskTotal > 0 && remote.DownloadBytes > disk.DiskFree)
        {
            throw new UserException(
                $"На диске мало места: нужно {Bytes.Format(remote.DownloadBytes)}, свободно {Bytes.Format(disk.DiskFree)} ({disk.ModelsFolder}).");
        }

        log.Add(ActivityLog.Command, "ollama pull " + name);
        var progress = new PullProgress(name, remote.DownloadBytes);
        await foreach (var line in client.PullAsync(name, cancellationToken))
        {
            report(progress.Next(line));
        }

        log.Add(ActivityLog.Info, $"Модель {name} скачана");
        Changed?.Invoke();
    }

    /// <summary>Adds a GGUF file from disk to Ollama.</summary>
    public async Task ImportAsync(string path, string name, CancellationToken cancellationToken)
    {
        if (!await IsGgufAsync(path, cancellationToken))
        {
            throw new UserException($"«{Path.GetFileName(path)}» не похож на модель: нужен файл в формате GGUF.");
        }

        await server.EnsureRunningAsync(cancellationToken);
        var state = await server.GetStateAsync(cancellationToken);
        var recipe = Path.Combine(Path.GetTempPath(), $"slop-{Guid.NewGuid():N}.modelfile");
        await File.WriteAllTextAsync(recipe, $"FROM \"{path}\"\n", cancellationToken);
        try
        {
            log.Add(ActivityLog.Command, $"ollama create {name} -f Modelfile  (FROM {path})");
            await RunOllamaAsync(state.ExecutablePath, ["create", name, "-f", recipe], cancellationToken);
            log.Add(ActivityLog.Info, $"Модель {name} добавлена из файла");
            Changed?.Invoke();
        }
        finally
        {
            File.Delete(recipe);
        }
    }

    /// <summary>Files of this format start with the letters "GGUF".</summary>
    private static async Task<bool> IsGgufAsync(string path, CancellationToken cancellationToken)
    {
        var signature = new byte[4];
        await using var file = File.OpenRead(path);
        var length = await file.ReadAtLeastAsync(signature, signature.Length, throwOnEndOfStream: false, cancellationToken);
        return length == signature.Length && signature.AsSpan().SequenceEqual("GGUF"u8);
    }

    internal async Task<ModelFacts> GetFactsAsync(string name, CancellationToken cancellationToken) =>
        await GetFactsAsync(await FindInstalledAsync(name, cancellationToken), cancellationToken);

    private async Task LoadAsync(
        string name,
        ModelFacts facts,
        JsonObject options,
        IReadOnlyList<RunningModel> running,
        CancellationToken cancellationToken)
    {
        var numCtx = NumberOf(options, NumCtx, 0);
        await MakeRoomAsync(name, facts, numCtx, running, cancellationToken);
        var elapsed = Stopwatch.StartNew();
        var details = string.Join(", ", options.Select(option => $"{option.Key} {option.Value}"));
        log.Add(ActivityLog.Command, $"ollama run {name}  ({details})");
        try
        {
            await client.LoadAsync(name, options, cancellationToken);
        }
        catch (UserException exception) when (IsOutOfMemory(exception.Message))
        {
            log.Add(ActivityLog.Error, exception.Message);
            throw new UserException(
                $"Не хватило памяти, чтобы включить «{name}» с окном {Bytes.FormatContext(numCtx)}. "
                + "Уменьшите окно контекста, закройте лишние программы или увеличьте файл подкачки Windows.");
        }

        _loadedByApp[name] = options;

        var loaded = (await client.ListRunningAsync(cancellationToken)).FirstOrDefault(item => item.Name == name);
        if (loaded != null)
        {
            var kvCacheType = settings.Current.Preferences.KvCacheType;
            settings.SaveMeasurement(name, new MemoryMeasurement(loaded.ContextLength, loaded.Size, kvCacheType));
            var gpuPercent = loaded.Size > 0 ? 100 * loaded.SizeVram / loaded.Size : 0;
            log.Add(
                ActivityLog.Info,
                $"{name} включена за {elapsed.Elapsed.TotalSeconds:0.0} с: {Bytes.Format(loaded.Size)}, на видеокарте {gpuPercent}%");
        }
    }

    private static bool IsOutOfMemory(string message) =>
        message.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
        || message.Contains("failed to allocate", StringComparison.OrdinalIgnoreCase);

    /// <summary>Unloads other models when the new one would not fit next to them.</summary>
    private async Task MakeRoomAsync(
        string name,
        ModelFacts facts,
        int numCtx,
        IReadOnlyList<RunningModel> running,
        CancellationToken cancellationToken)
    {
        var others = running.Where(item => item.Name != name).ToArray();
        if (others.Length == 0)
        {
            return;
        }

        var current = running.Where(item => item.Name == name).ToArray();
        var freeNow = BudgetFor(monitor.Read(), current);
        var measurement = settings.Current.Measurements.GetValueOrDefault(name);
        var required = MemoryEstimator.Estimate(facts.Architecture, numCtx, settings.Current.Preferences.KvCacheType, measurement);
        var hasRoom = freeNow.HasGpu
            ? required.TotalBytes <= freeNow.GpuRoom
            : required.TotalBytes <= freeNow.RamAvailable;
        if (hasRoom)
        {
            return;
        }

        foreach (var other in others)
        {
            log.Add(ActivityLog.Command, $"ollama stop {other.Name}  (освобождаю память)");
            await client.UnloadAsync(other.Name, cancellationToken);
            await WaitUntilUnloadedAsync(other.Name, cancellationToken);
            _loadedByApp.TryRemove(other.Name, out _);
        }
    }

    /// <summary>Options of a loaded model, or nothing when the user has chosen other settings since.</summary>
    private JsonObject OptionsInUse(string name, RunningModel loaded)
    {
        var profile = settings.ProfileFor(name);
        var hasSameContext = profile.NumCtx == ModelProfile.AutoContext || profile.NumCtx == loaded.ContextLength;
        var used = _loadedByApp.GetValueOrDefault(name, new JsonObject { [NumCtx] = loaded.ContextLength });
        var hasSameLayers = profile.NumGpu == ModelProfile.AutoGpuLayers
            || profile.NumGpu == NumberOf(used, NumGpu, ModelProfile.AutoGpuLayers);
        var isSameLoad = NumberOf(used, NumCtx, 0) == loaded.ContextLength;
        var hasSameSource = profile.ReadsFromDisk == used.ContainsKey(UseMmap);
        return hasSameContext && hasSameLayers && isSameLoad && hasSameSource ? used : [];
    }

    private JsonObject OptionsToLoad(string name, ModelFacts facts, IReadOnlyList<RunningModel> running)
    {
        var profile = settings.ProfileFor(name);
        var system = monitor.Read();
        var fit = Evaluate(name, facts, system, BudgetFor(system, running), profile.NumCtx);
        if (fit.IsCommitLimited)
        {
            // Trying anyway would take the last memory Windows has, and other programs would start to crash.
            throw new UserException(fit.Explanation);
        }

        var options = new JsonObject { [NumCtx] = fit.NumCtx };
        if (profile.NumGpu != ModelProfile.AutoGpuLayers)
        {
            options[NumGpu] = profile.NumGpu;
        }

        if (profile.ReadsFromDisk)
        {
            options[UseMmap] = true;
        }

        return options;
    }

    private ModelCard CreateCard(
        InstalledModel model,
        ModelFacts facts,
        RunningModel? loaded,
        SystemSnapshot system,
        MemoryBudget budget)
    {
        var profile = settings.ProfileFor(model.Name);
        var context = loaded != null && profile.NumCtx == ModelProfile.AutoContext ? loaded.ContextLength : profile.NumCtx;
        return new ModelCard
        {
            Name = model.Name,
            SizeBytes = model.Size,
            ParameterSize = model.Details.ParameterSize,
            Quantization = model.Details.QuantizationLevel,
            Family = model.Details.Family,
            Capabilities = facts.Capabilities,
            IsLoaded = loaded != null,
            IsLoading = _loading.ContainsKey(model.Name),
            LoadedContext = loaded?.ContextLength ?? 0,
            LoadedBytes = loaded?.Size ?? 0,
            LoadedVramBytes = loaded?.SizeVram ?? 0,
            NeedsReload = loaded != null && OptionsInUse(model.Name, loaded).Count == 0,
            Profile = profile,
            Fit = Evaluate(model.Name, facts, system, budget, context),
        };
    }

    private FitReport Evaluate(string name, ModelFacts facts, SystemSnapshot system, MemoryBudget budget, int numCtx) =>
        FitAdvisor.Evaluate(
            facts.Architecture,
            system,
            budget,
            settings.Current.Preferences.KvCacheType,
            numCtx,
            settings.Current.Measurements.GetValueOrDefault(name),
            settings.ProfileFor(name).ReadsFromDisk);

    private static MemoryBudget BudgetFor(SystemSnapshot system, IReadOnlyList<RunningModel> running)
    {
        var vram = running.Sum(model => model.SizeVram);
        var ram = running.Sum(model => model.Size - model.SizeVram);
        return MemoryBudget.From(system, vram, ram);
    }

    private static int NumberOf(JsonObject options, string name, int fallback) => options[name]?.GetValue<int>() ?? fallback;

    private async Task<InstalledModel> FindInstalledAsync(string name, CancellationToken cancellationToken)
    {
        var installed = await client.ListModelsAsync(cancellationToken);
        return installed.FirstOrDefault(model => model.Name == name)
            ?? throw new UserException($"Модель «{name}» не установлена.");
    }

    private async Task<ModelFacts> GetFactsAsync(InstalledModel model, CancellationToken cancellationToken)
    {
        if (_facts.TryGetValue(model.Name, out var known) && known.Digest == model.Digest)
        {
            return known;
        }

        var details = await client.ShowAsync(model.Name, cancellationToken);
        var capabilities = details.Capabilities ?? ["completion"];
        var architecture = ModelArchitecture.FromModelInfo(details.ModelInfo, model.Size);
        var facts = new ModelFacts(
            model.Digest,
            capabilities,
            details.Thinking?.Values ?? [],
            architecture with { HasVision = architecture.HasVision || capabilities.Contains("vision") });
        _facts[model.Name] = facts;
        return facts;
    }

    private async Task WaitUntilUnloadedAsync(string name, CancellationToken cancellationToken)
    {
        // Ollama answers at once, but the memory is freed a moment later.
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            var running = await client.ListRunningAsync(cancellationToken);
            if (running.All(model => model.Name != name))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
        }
    }

    private async Task RunOllamaAsync(string executable, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["OLLAMA_HOST"] = new Uri(settings.Current.Preferences.OllamaUrl).Authority;
        using var process = Process.Start(startInfo) ?? throw new UserException("Не удалось запустить ollama.exe.");
        try
        {
            var errors = await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
            {
                throw new UserException("Ollama: " + errors.Trim().Split('\n')[^1]);
            }
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }

    /// <summary>Adds up the layers Ollama downloads in parallel.</summary>
    private sealed class PullProgress(string name, long totalBytes)
    {
        private readonly Dictionary<string, long> _completed = [];
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private long _startedAt = -1;

        public PullState Next(PullLine line)
        {
            if (line.Digest.Length > 0)
            {
                _completed[line.Digest] = Math.Max(line.Completed, _completed.GetValueOrDefault(line.Digest));
            }

            var completed = _completed.Values.Sum();
            if (_startedAt < 0 && completed > 0)
            {
                // A resumed download starts from what is already on disk, which is not speed.
                _startedAt = completed;
                _elapsed.Restart();
            }

            var seconds = _elapsed.Elapsed.TotalSeconds;
            var speed = _startedAt >= 0 && seconds > 1 ? (completed - _startedAt) / seconds : 0;
            return new PullState(name, Translate(line.Status), completed, Math.Max(totalBytes, completed), speed, "", false);
        }

        private static string Translate(string status)
        {
            if (status.StartsWith("pulling manifest", StringComparison.Ordinal))
            {
                return "Подготовка";
            }

            if (status.StartsWith("verifying", StringComparison.Ordinal))
            {
                return "Проверка";
            }

            return status.StartsWith("pulling", StringComparison.Ordinal) ? "Скачивание" : "Завершение";
        }
    }
}
