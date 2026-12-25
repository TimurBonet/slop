using System.Text.Json;
using Slop.Core.Settings;

namespace Slop.Core.Providers;

/// <summary>A service the app knows how to connect: only the key is needed.</summary>
public sealed record ProviderPreset
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BaseUrl { get; init; }

    /// <summary>What is free and how much of it.</summary>
    public string Terms { get; init; } = "";

    /// <summary>What the service does with the messages.</summary>
    public string Privacy { get; init; } = "";

    /// <summary>Page where the user gets a key.</summary>
    public string KeyPage { get; init; } = "";

    /// <summary>
    /// The service shows its models to everyone, so the key is checked with a request to this model.
    /// Empty when the list of models itself needs a key.
    /// </summary>
    public string KeyCheckModel { get; init; } = "";

    /// <summary>Program on this computer, not a cloud.</summary>
    public bool IsLocal { get; init; }

    /// <summary>How the program calls itself in the Windows list of installed programs.</summary>
    public string ProgramName { get; init; } = "";

    /// <summary>What to do in the program so that it accepts connections.</summary>
    public string Hint { get; init; } = "";
}

public sealed record ProviderModel
{
    /// <summary>Name used in chats: the service and the model together.</summary>
    public required string Name { get; init; }

    /// <summary>Name inside the service.</summary>
    public required string Id { get; init; }

    /// <summary>0 when the service does not tell.</summary>
    public int ContextLength { get; init; }
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<JsonElement> ThinkValues { get; init; } = [];
    public ModelProfile Profile { get; init; } = new();
}

/// <summary>A connected service as the UI shows it. The key itself never leaves the program.</summary>
public sealed record ProviderCard
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BaseUrl { get; init; }
    public bool IsLocal { get; init; }
    public string Error { get; init; } = "";
    public IReadOnlyList<ProviderModel> Models { get; init; } = [];
}

public enum LocalProgramStatus
{
    NotFound,
    Installed,
    Running,
}

public sealed record LocalProgram(ProviderPreset Preset, LocalProgramStatus Status);

/// <summary>Name of a model from a service, such as "openrouter::z-ai/glm-5.3:free". Ollama names never contain "::".</summary>
public static class ProviderModelName
{
    private const string Separator = "::";

    public static bool IsMatch(string name) => name.Contains(Separator, StringComparison.Ordinal);

    public static string Create(string providerId, string modelId) => providerId + Separator + modelId;

    public static (string ProviderId, string ModelId) Parse(string name)
    {
        var position = name.IndexOf(Separator, StringComparison.Ordinal);
        return (name[..position], name[(position + Separator.Length)..]);
    }
}
