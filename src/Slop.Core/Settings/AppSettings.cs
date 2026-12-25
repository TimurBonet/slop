using Slop.Core.Fit;

namespace Slop.Core.Settings;

public enum ToolPolicy
{
    Ask,
    Allow,
    Deny,
}

/// <summary>What the user edits on the settings page.</summary>
public sealed record Preferences
{
    public string OllamaUrl { get; init; } = "http://127.0.0.1:11434";

    /// <summary>Empty means: find ollama.exe automatically.</summary>
    public string OllamaPath { get; init; } = "";

    public string Theme { get; init; } = "auto";

    /// <summary>File name of the user's picture behind the chat; empty means there is none.</summary>
    public string BackgroundImage { get; init; } = "";

    /// <summary>How well the picture is seen, in percent. The rest is covered by the colour of the page.</summary>
    public int BackgroundVisibility { get; init; } = 60;

    public bool UnloadOnExit { get; init; } = true;

    /// <summary>Used only by a server this app starts itself.</summary>
    public KvCacheType KvCacheType { get; init; } = KvCacheType.F16;

    public string SystemPrompt { get; init; } = "";

    /// <summary>Empty means: the first IDE found.</summary>
    public string PreferredIde { get; init; } = "";

    public Dictionary<string, ToolPolicy> ToolPolicies { get; init; } = [];

    /// <summary>Model of a connected service that the agent may ask for advice. Empty means there is none.</summary>
    public string AdvisorModel { get; init; } = "";

    /// <summary>Empty means the folder in Documents.</summary>
    public string KnowledgeFolder { get; init; } = "";
}

public sealed record ModelProfile
{
    public const int AutoContext = 0;
    public const int AutoGpuLayers = -1;

    public int NumCtx { get; init; } = AutoContext;

    public int NumGpu { get; init; } = AutoGpuLayers;

    public double? Temperature { get; init; }

    public double? TopP { get; init; }

    public int? TopK { get; init; }

    public double? RepeatPenalty { get; init; }

    /// <summary>
    /// The part of the model that is not on the video card is read from the SSD when needed
    /// instead of being copied to RAM.
    /// </summary>
    public bool ReadsFromDisk { get; init; }
}

/// <summary>A connected cloud or another program with the OpenAI protocol.</summary>
public sealed record ProviderSettings
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string BaseUrl { get; init; } = "";

    /// <summary>The key encrypted by Windows for this user; empty when the service needs none.</summary>
    public string ProtectedKey { get; init; } = "";
}

public sealed record AppSettings
{
    public Preferences Preferences { get; init; } = new();

    public Dictionary<string, ModelProfile> ModelProfiles { get; init; } = [];

    /// <summary>Real memory use seen after a load; makes later estimates exact.</summary>
    public Dictionary<string, MemoryMeasurement> Measurements { get; init; } = [];

    public string LastModel { get; init; } = "";

    public List<ProviderSettings> Providers { get; init; } = [];
}
