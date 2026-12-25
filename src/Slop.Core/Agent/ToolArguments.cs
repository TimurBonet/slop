using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Slop.Core.Agent;

/// <summary>Models often send numbers as strings and leave fields out, so reading is tolerant.</summary>
internal sealed class ToolArguments(JsonElement arguments)
{
    private readonly JsonElement _arguments = Unwrap(arguments);

    /// <summary>Describes the arguments of a tool to the model.</summary>
    public static JsonObject Schema(params (string Name, string Type, string Description, bool IsRequired)[] parameters)
    {
        var properties = new JsonObject();
        foreach (var parameter in parameters)
        {
            properties[parameter.Name] = new JsonObject
            {
                ["type"] = parameter.Type,
                ["description"] = parameter.Description,
            };
        }

        var required = parameters.Where(parameter => parameter.IsRequired).Select(parameter => (JsonNode)parameter.Name);
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.ToArray()),
        };
    }

    public string Text(string name)
    {
        var value = Value(name);
        return value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : throw new ToolException($"Argument \"{name}\" is required and must be a string.");
    }

    public string OptionalText(string name, string fallback)
    {
        var value = Value(name);
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        return text.Length > 0 ? text : fallback;
    }

    public int Number(string name, int fallback)
    {
        var value = Value(name);
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? (int)Math.Clamp(number, int.MinValue, int.MaxValue)
            : fallback;
    }

    private JsonElement Value(string name) =>
        _arguments.ValueKind == JsonValueKind.Object && _arguments.TryGetProperty(name, out var value) ? value : default;

    /// <summary>Small models sometimes put the whole call into the arguments: {"function": "read_file", "parameters": {...}}.</summary>
    private static JsonElement Unwrap(JsonElement arguments)
    {
        var isCall = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("function", out _);
        return isCall && arguments.TryGetProperty("parameters", out var inner) && inner.ValueKind == JsonValueKind.Object
            ? inner
            : arguments;
    }
}
