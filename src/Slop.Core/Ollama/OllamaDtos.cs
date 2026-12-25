using System.Text.Json;

namespace Slop.Core.Ollama;

public sealed record InstalledModel
{
    public string Name { get; init; } = "";
    public string Digest { get; init; } = "";
    public long Size { get; init; }
    public DateTimeOffset ModifiedAt { get; init; }
    public InstalledModelDetails Details { get; init; } = new();
}

public sealed record InstalledModelDetails
{
    public string Family { get; init; } = "";
    public string ParameterSize { get; init; } = "";
    public string QuantizationLevel { get; init; } = "";
}

public sealed record RunningModel
{
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public long SizeVram { get; init; }
    public int ContextLength { get; init; }
}

public sealed record ShowResponse
{
    // Older servers leave these fields out or send null.
    public List<string>? Capabilities { get; init; }
    public ThinkingSupport? Thinking { get; init; }
    public JsonElement ModelInfo { get; init; }
}

/// <summary>Values the "think" option accepts: true/false or levels such as "low" and "high".</summary>
public sealed record ThinkingSupport
{
    public List<JsonElement>? Values { get; init; }
}

public sealed record PullLine
{
    public string Status { get; init; } = "";
    public string Digest { get; init; } = "";
    public long Total { get; init; }
    public long Completed { get; init; }
    public string Error { get; init; } = "";
}

public sealed record ChatChunk
{
    public ChunkMessage Message { get; init; } = new();
    public bool Done { get; init; }
    public string DoneReason { get; init; } = "";
    public int PromptEvalCount { get; init; }
    public int EvalCount { get; init; }
    public long EvalDuration { get; init; }
    public long TotalDuration { get; init; }
    public string Error { get; init; } = "";
}

public sealed record ChunkMessage
{
    public string Content { get; init; } = "";
    public string Thinking { get; init; } = "";
    public List<ChunkToolCall>? ToolCalls { get; init; }
}

public sealed record ChunkToolCall
{
    public ChunkFunction Function { get; init; } = new();

    /// <summary>JSON that must be returned to the service together with the call; empty for Ollama.</summary>
    public string Extra { get; init; } = "";
}

public sealed record ChunkFunction
{
    public string Name { get; init; } = "";
    public JsonElement Arguments { get; init; }
}
