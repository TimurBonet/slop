using System.Text.Json;
using Slop.Core.Files;
using Slop.Core.Knowledge;

namespace Slop.Core.Chat;

public enum MessageRole
{
    User,
    Assistant,
    Tool,
}

public enum ToolStatus
{
    Running,
    Done,
    Failed,
    Denied,
}

/// <param name="Extra">JSON some services want back together with the call; usually empty.</param>
public sealed record MessageToolCall(string Name, JsonElement Arguments, string Extra = "");

public sealed record MessageStats(int PromptTokens, int AnswerTokens, double TokensPerSecond, double Seconds);

public sealed record ChatMessage
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public MessageRole Role { get; init; }
    public string Content { get; init; } = "";
    public string Thinking { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public IReadOnlyList<Attachment> Attachments { get; init; } = [];

    /// <summary>What was found in the knowledge base for this question.</summary>
    public IReadOnlyList<KnowledgeFragment> Knowledge { get; init; } = [];

    /// <summary>Filled in answers.</summary>
    public string Model { get; init; } = "";
    public IReadOnlyList<MessageToolCall> ToolCalls { get; init; } = [];
    public MessageStats? Stats { get; init; }
    public bool IsStopped { get; init; }

    /// <summary>The answer reached the end of the context window and was cut.</summary>
    public bool IsCut { get; init; }
    public string Error { get; init; } = "";

    /// <summary>Filled in tool results.</summary>
    public string ToolName { get; init; } = "";
    public string ToolTitle { get; init; } = "";
    public string ToolTarget { get; init; } = "";
    public string ToolPreview { get; init; } = "";
    public ToolStatus ToolStatus { get; init; }
}

public sealed record Conversation
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.Now;
    public bool IsPinned { get; init; }
    public string Model { get; init; } = "";
    public string SystemPrompt { get; init; } = "";
    public bool IsAgentEnabled { get; init; }
    public bool IsThinkingEnabled { get; init; } = true;
    public bool IsKnowledgeEnabled { get; init; }

    /// <summary>The app asks the advisor how to do the task before the agent starts.</summary>
    public bool AsksAdvisorFirst { get; init; }
    public string WorkspaceFolder { get; init; } = "";
    public IReadOnlyList<ChatMessage> Messages { get; init; } = [];
}

public sealed record ConversationSummary(string Id, string Title, DateTimeOffset UpdatedAt, bool IsPinned, string Model);
