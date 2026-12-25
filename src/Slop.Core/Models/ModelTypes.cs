using System.Text.Json;
using Slop.Core.Fit;
using Slop.Core.Settings;

namespace Slop.Core.Models;

/// <summary>An installed model with everything the UI shows about it.</summary>
public sealed record ModelCard
{
    public string Name { get; init; } = "";
    public long SizeBytes { get; init; }
    public string ParameterSize { get; init; } = "";
    public string Quantization { get; init; } = "";
    public string Family { get; init; } = "";
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public bool IsLoaded { get; init; }
    public bool IsLoading { get; init; }
    public int LoadedContext { get; init; }
    public long LoadedBytes { get; init; }
    public long LoadedVramBytes { get; init; }

    /// <summary>The settings were changed after the model was switched on.</summary>
    public bool NeedsReload { get; init; }
    public ModelProfile Profile { get; init; } = new();
    public FitReport Fit { get; init; } = new();
}

public sealed record PullState(string Name, string Status, long CompletedBytes, long TotalBytes, double BytesPerSecond, string Error, bool IsDone);

internal record ModelAbilities(IReadOnlyList<string> Capabilities, IReadOnlyList<JsonElement> ThinkValues);

/// <summary>What the model can do and how it is described; does not change until the model is updated.</summary>
internal sealed record ModelFacts(
    string Digest,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<JsonElement> ThinkValues,
    ModelArchitecture Architecture) : ModelAbilities(Capabilities, ThinkValues);
