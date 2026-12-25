using System.Diagnostics;
using Slop.Core.Common;
using Slop.Core.Fit;
using Slop.Core.Settings;

namespace Slop.Core.Ollama;

public enum ServerStatus
{
    NotInstalled,
    Stopped,
    Running,
}

public sealed record ServerState(ServerStatus Status, string Version, string ExecutablePath, bool StartedByApp);

/// <summary>Starts and stops "ollama serve" in the background, without a console window.</summary>
/// <param name="searchesForProgram">False: use only the path from the settings.</param>
public sealed class OllamaServer(OllamaClient client, SettingsStore settings, ActivityLog log, bool searchesForProgram) : IDisposable
{
    private const string TrayProcessName = "ollama app";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(300);

    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly ChildProcessJob _job = new();
    private Process? _process;

    public async Task<ServerState> GetStateAsync(CancellationToken cancellationToken)
    {
        var executable = FindExecutable();
        var version = await client.TryGetVersionAsync(cancellationToken);
        if (version.Length > 0)
        {
            return new ServerState(ServerStatus.Running, version, executable, IsStartedByApp());
        }

        var status = executable.Length > 0 ? ServerStatus.Stopped : ServerStatus.NotInstalled;
        return new ServerState(status, "", executable, false);
    }

    /// <summary>Does nothing when a server already answers, no matter who started it.</summary>
    public async Task EnsureRunningAsync(CancellationToken cancellationToken)
    {
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            var version = await client.TryGetVersionAsync(cancellationToken);
            if (version.Length == 0)
            {
                await StartAsync(cancellationToken);
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Memory options such as the KV cache type are read by Ollama only at start,
    /// so applying them means replacing the running server with our own.
    /// </summary>
    public async Task RestartAsync(CancellationToken cancellationToken)
    {
        StopOwnProcess();
        StopForeignServer();
        await EnsureRunningAsync(cancellationToken);
    }

    public void Stop()
    {
        if (!IsStartedByApp())
        {
            throw new UserException("Этот сервер запущен не приложением, поэтому приложение его не останавливает.");
        }

        StopOwnProcess();
    }

    public void Dispose()
    {
        StopOwnProcess();
        _job.Dispose();
        _startGate.Dispose();
    }

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var executable = FindExecutable();
        if (executable.Length == 0)
        {
            throw new UserException("Ollama не установлена. Установите её на странице «Система».");
        }

        var startInfo = new ProcessStartInfo(executable, "serve")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var preferences = settings.Current.Preferences;
        startInfo.Environment["OLLAMA_HOST"] = new Uri(preferences.OllamaUrl).Authority;
        startInfo.Environment["OLLAMA_FLASH_ATTENTION"] = "1";
        startInfo.Environment["OLLAMA_KV_CACHE_TYPE"] = preferences.KvCacheType.ToOllamaName();
        startInfo.Environment["OLLAMA_NUM_PARALLEL"] = "1";

        log.Add(ActivityLog.Command, "ollama serve");
        var process = Process.Start(startInfo) ?? throw new UserException("Не удалось запустить ollama.exe.");
        _job.Add(process);
        _process = process;
        process.OutputDataReceived += (_, line) => AddServerLine(line.Data);
        process.ErrorDataReceived += (_, line) => AddServerLine(line.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await WaitUntilReadyAsync(process, cancellationToken);
    }

    private async Task WaitUntilReadyAsync(Process process, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < StartTimeout)
        {
            if (process.HasExited)
            {
                throw new UserException("Сервер Ollama сразу завершился. Подробности в журнале на странице «Система».");
            }

            var version = await client.TryGetVersionAsync(cancellationToken);
            if (version.Length > 0)
            {
                log.Add(ActivityLog.Info, $"Сервер Ollama {version} запущен");
                return;
            }

            await Task.Delay(PollInterval, cancellationToken);
        }

        StopOwnProcess();
        throw new UserException("Сервер Ollama не ответил за 40 секунд.");
    }

    private bool IsStartedByApp() => _process != null && !_process.HasExited;

    private void StopOwnProcess()
    {
        var process = _process;
        _process = null;
        if (process == null)
        {
            return;
        }

        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(TimeSpan.FromSeconds(5));
            log.Add(ActivityLog.Info, "Сервер Ollama остановлен");
        }

        process.Dispose();
    }

    private void StopForeignServer()
    {
        var port = new Uri(settings.Current.Preferences.OllamaUrl).Port;
        var processId = PortOwner.FindProcessId(port);
        if (processId == PortOwner.NotFound)
        {
            return;
        }

        using var server = Process.GetProcessById(processId);
        if (!server.ProcessName.StartsWith("ollama", StringComparison.OrdinalIgnoreCase))
        {
            throw new UserException($"Порт {port} занят другой программой: {server.ProcessName}.");
        }

        // The tray app starts its server again as soon as it disappears, so it goes first.
        foreach (var tray in Process.GetProcessesByName(TrayProcessName))
        {
            using (tray)
            {
                tray.Kill();
                tray.WaitForExit(TimeSpan.FromSeconds(5));
            }
        }

        if (!server.HasExited)
        {
            server.Kill(entireProcessTree: true);
            server.WaitForExit(TimeSpan.FromSeconds(5));
        }

        log.Add(ActivityLog.Info, "Прежний сервер Ollama остановлен");
    }

    private void AddServerLine(string? line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            log.Add(ActivityLog.Server, line);
        }
    }

    private string FindExecutable()
    {
        var configured = settings.Current.Preferences.OllamaPath;
        if (!searchesForProgram)
        {
            return File.Exists(configured) ? configured : "";
        }

        var programFolders = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Ollama"),
        };
        var pathFolders = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return programFolders
            .Concat(pathFolders)
            .Select(folder => Path.Combine(folder, "ollama.exe"))
            .Prepend(configured)
            .FirstOrDefault(File.Exists) ?? "";
    }
}
