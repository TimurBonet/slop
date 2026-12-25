using System.Text.Json.Nodes;
using Slop.Core.Settings;

namespace Slop.Core.Agent;

/// <summary>A problem reported back to the model so that it can try again.</summary>
public sealed class ToolException(string message) : Exception(message);

/// <param name="Title">Name shown to the user.</param>
/// <param name="Description">Explanation for the model.</param>
/// <param name="CanAlwaysAllow">False for tools that must be confirmed every time.</param>
public sealed record ToolDefinition(string Name, string Title, string Description, JsonObject Parameters, bool CanAlwaysAllow)
{
    /// <summary>What happens until the user chooses otherwise in the settings.</summary>
    public ToolPolicy DefaultPolicy { get; init; } = ToolPolicy.Ask;
}

public enum PreviewKind
{
    None,
    Diff,
    Command,
    Text,
}

/// <summary>A tool call that is checked and described, but not executed yet.</summary>
public sealed record PreparedAction
{
    public required string ToolName { get; init; }

    public required string Title { get; init; }

    public required string Target { get; init; }

    public PreviewKind PreviewKind { get; init; }

    public string Preview { get; init; } = "";

    /// <summary>Such actions are always confirmed, whatever the settings say.</summary>
    public bool IsOutsideWorkspace { get; init; }

    public string Warning { get; init; } = "";

    /// <summary>What "allow until the end of the chat" applies to.</summary>
    public required string PermissionScope { get; init; }

    public required Func<CancellationToken, Task<string>> ExecuteAsync { get; init; }
}
