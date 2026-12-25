using System.Text.Json;

namespace Slop.Core.Providers;

/// <summary>Reads the model list. Every service describes its models a little differently.</summary>
internal static class ProviderModelReader
{
    private const string FreeSuffix = ":free";

    private static readonly string[] ContextFields =
        ["context_length", "context_window", "max_context_length", "inputTokenLimit"];

    /// <summary>For services that do not say what the model can do.</summary>
    private static readonly string[] SeeingNames =
        ["vision", "-vl", "vlm", "internvl", "omni", "llama-4", "gemma-3", "gemma-4", "pixtral", "gemini"];

    private static readonly string[] NotForChat =
        ["embed", "whisper", "tts", "image", "live", "transcribe", "guard", "orpheus", "audio", "robotics", "computer-use", "moderation",
        "detector", "translate", "clip", "gliner", "starcoder"];

    public static IReadOnlyList<ProviderModel> Read(string providerId, JsonElement response)
    {
        var list = ArrayOf(response, "data").Concat(ArrayOf(response, "models"));
        return list
            .Where(model => providerId != ProviderCatalog.OpenRouter || IsFreeOpenRouterModel(model))
            .Select(model => Create(providerId, model))
            .Where(model => providerId == ProviderCatalog.OpenRouter || IsForChat(providerId, model.Id))
            .DistinctBy(model => model.Id)
            .OrderBy(model => model.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static ProviderModel Create(string providerId, JsonElement model)
    {
        var id = TextOf(model, "id");
        if (id.Length == 0)
        {
            id = TextOf(model, "name");
        }

        id = id.StartsWith("models/", StringComparison.Ordinal) ? id["models/".Length..] : id;
        return new ProviderModel
        {
            Name = ProviderModelName.Create(providerId, id),
            Id = id,
            ContextLength = ContextFields.Select(field => NumberOf(model, field)).FirstOrDefault(length => length > 0),
            Capabilities = CapabilitiesOf(id, model).ToArray(),
            ThinkValues = ThinkValuesOf(model),
        };
    }

    /// <summary>Paid models are not shown, so that a request can never cost money.</summary>
    private static bool IsFreeOpenRouterModel(JsonElement model)
    {
        var id = TextOf(model, "id");
        var writesOnlyText = TextsOf(Child(Child(model, "architecture"), "output_modalities")).All(kind => kind == "text");

        // Names with "~" repeat other models of the list.
        return id.EndsWith(FreeSuffix, StringComparison.Ordinal) && !id.StartsWith('~') && writesOnlyText;
    }

    private static bool IsForChat(string providerId, string id)
    {
        var isKnownFamily = providerId != ProviderCatalog.Google || id.StartsWith("gemini-", StringComparison.Ordinal);

        // "Model:Provider" is served by a paid company connected to the account of the user.
        var isFree = providerId != ProviderCatalog.ModelScope || !id.Contains(':');
        return isKnownFamily && isFree && !NotForChat.Any(word => id.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> CapabilitiesOf(string id, JsonElement model)
    {
        yield return "completion";

        var parameters = TextsOf(Child(model, "supported_parameters"));
        if (parameters.Count == 0 || parameters.Contains("tools"))
        {
            yield return "tools";
        }

        var inputs = TextsOf(Child(Child(model, "architecture"), "input_modalities"));
        var canSee = inputs.Count > 0
            ? inputs.Contains("image")
            : TextOf(model, "type") == "vlm" || SeeingNames.Any(word => id.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (canSee)
        {
            yield return "vision";
        }

        if (parameters.Contains("reasoning"))
        {
            yield return "thinking";
        }
    }

    private static JsonElement[] ThinkValuesOf(JsonElement model)
    {
        var reasoning = Child(model, "reasoning");
        var isMandatory = Child(reasoning, "mandatory").ValueKind == JsonValueKind.True;
        if (!isMandatory)
        {
            return [JsonElement.Parse("true"), JsonElement.Parse("false")];
        }

        var efforts = Child(reasoning, "supported_efforts");
        return efforts.ValueKind == JsonValueKind.Array && efforts.GetArrayLength() > 0
            ? OrderedEfforts(efforts)
            : [JsonElement.Parse("true")];
    }

    /// <summary>From short to long: the first one is used when the user turns thinking off.</summary>
    private static JsonElement[] OrderedEfforts(JsonElement efforts)
    {
        string[] order = ["minimal", "low", "medium", "high"];
        var known = efforts.EnumerateArray().Where(effort => order.Contains(effort.GetString())).ToArray();
        return known.OrderBy(effort => Array.IndexOf(order, effort.GetString())).ToArray();
    }

    private static IEnumerable<JsonElement> ArrayOf(JsonElement parent, string name)
    {
        var child = Child(parent, name);
        return child.ValueKind == JsonValueKind.Array ? child.EnumerateArray() : [];
    }

    private static List<string> TextsOf(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? "").ToList()
            : [];

    private static string TextOf(JsonElement parent, string name)
    {
        var child = Child(parent, name);
        return child.ValueKind == JsonValueKind.String ? child.GetString() ?? "" : "";
    }

    private static int NumberOf(JsonElement parent, string name)
    {
        var child = Child(parent, name);
        return child.ValueKind == JsonValueKind.Number && child.TryGetInt32(out var number) ? number : 0;
    }

    private static JsonElement Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var child) ? child : default;
}
