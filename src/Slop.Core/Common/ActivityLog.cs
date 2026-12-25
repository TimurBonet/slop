namespace Slop.Core.Common;

public sealed record LogEntry(DateTimeOffset Time, string Kind, string Text);

/// <summary>Everything the app does in the background instead of the user typing it in a console.</summary>
public sealed class ActivityLog
{
    public const string Command = "command";
    public const string Info = "info";
    public const string Error = "error";
    public const string Server = "server";

    private const int MaxEntries = 500;

    private readonly Lock _lock = new();
    private readonly Queue<LogEntry> _entries = new();

    public event Action<LogEntry>? Added;

    public void Add(string kind, string text)
    {
        var entry = new LogEntry(DateTimeOffset.Now, kind, text);
        lock (_lock)
        {
            _entries.Enqueue(entry);
            if (_entries.Count > MaxEntries)
            {
                _entries.Dequeue();
            }
        }

        Added?.Invoke(entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_lock)
        {
            return _entries.ToArray();
        }
    }
}
