using System.Collections.Concurrent;
using Slop.Core.Common;

namespace Slop.Core.Models;

/// <summary>Downloads that run in the background while the user does something else.</summary>
public sealed class DownloadManager(ModelService models, ActivityLog log)
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(250);

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();
    private readonly ConcurrentDictionary<string, PullState> _states = new();

    public event Action<PullState>? Progress;

    public IReadOnlyList<PullState> States => _states.Values.ToArray();

    public void Start(string name)
    {
        var cancellation = new CancellationTokenSource();
        if (!_active.TryAdd(name, cancellation))
        {
            cancellation.Dispose();
            throw new UserException($"«{name}» уже скачивается.");
        }

        Publish(new PullState(name, "Подготовка", 0, 0, 0, "", false));
        _ = RunAsync(name, cancellation);
    }

    /// <summary>Ollama keeps the downloaded part, so the next start continues from the same place.</summary>
    public void Pause(string name)
    {
        if (_active.TryGetValue(name, out var cancellation))
        {
            cancellation.Cancel();
        }
    }

    public void Dismiss(string name)
    {
        if (!_active.ContainsKey(name))
        {
            _states.TryRemove(name, out _);
        }
    }

    private async Task RunAsync(string name, CancellationTokenSource cancellation)
    {
        var lastReport = DateTime.MinValue;
        try
        {
            await models.PullAsync(
                name,
                state =>
                {
                    _states[name] = state;
                    if (DateTime.UtcNow - lastReport >= ReportInterval)
                    {
                        lastReport = DateTime.UtcNow;
                        Progress?.Invoke(state);
                    }
                },
                cancellation.Token);
            Finish(name, state => state with { Status = "Готово", CompletedBytes = state.TotalBytes, IsDone = true });
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            // Ollama may answer the pause with its own "context canceled" error, which is not a failure.
            Finish(name, state => state with { Status = "Пауза", BytesPerSecond = 0 });
        }
        catch (Exception exception) when (exception is UserException or IOException or HttpRequestException)
        {
            log.Add(ActivityLog.Error, $"{name}: {exception.Message}");
            Finish(name, state => state with { Status = "Ошибка", BytesPerSecond = 0, Error = exception.Message });
        }
    }

    private void Finish(string name, Func<PullState, PullState> change)
    {
        if (_active.TryRemove(name, out var cancellation))
        {
            cancellation.Dispose();
        }

        Publish(change(_states[name]));
    }

    private void Publish(PullState state)
    {
        _states[state.Name] = state;
        Progress?.Invoke(state);
    }
}
