using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Slop.Core.Common;

public static class Json
{
    /// <summary>Format used between the window and the UI and for files on disk.</summary>
    public static readonly JsonSerializerOptions App = Create(JsonNamingPolicy.CamelCase);

    /// <summary>Format of the Ollama HTTP API.</summary>
    public static readonly JsonSerializerOptions Ollama = Create(JsonNamingPolicy.SnakeCaseLower);

    private static JsonSerializerOptions Create(JsonNamingPolicy naming)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = naming,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
