using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Slop.Core.Agent;

public sealed record ToolCall(string Name, JsonElement Arguments);

public sealed record ParsedReply(string Text, IReadOnlyList<ToolCall> Calls);

/// <summary>
/// Some models write a tool call as plain JSON in the answer instead of using the tool field.
/// This finds such calls and removes them from the text.
/// </summary>
public static partial class ToolCallParser
{
    public static ParsedReply Parse(string reply)
    {
        var calls = new List<ToolCall>();
        var text = TaggedPattern().Replace(reply, match => TakeCalls(match, calls));
        text = FencedPattern().Replace(text, match => TakeCalls(match, calls));
        if (calls.Count == 0)
        {
            var found = ReadCalls(text.Trim());
            if (found.Count > 0)
            {
                return new ParsedReply("", found);
            }
        }

        return new ParsedReply(calls.Count > 0 ? text.Trim() : reply, calls);
    }

    private static string TakeCalls(Match match, List<ToolCall> calls)
    {
        var found = ReadCalls(match.Groups[1].Value.Trim());
        calls.AddRange(found);
        return found.Count > 0 ? "" : match.Value;
    }

    private static List<ToolCall> ReadCalls(string json)
    {
        if (!json.StartsWith('{') && !json.StartsWith('['))
        {
            return [];
        }

        var root = ParseTolerant(json);
        if (root.ValueKind == JsonValueKind.Array)
        {
            var calls = root.EnumerateArray().SelectMany(ReadCall).ToList();
            return calls.Count == root.GetArrayLength() ? calls : [];
        }

        return ReadCall(root).ToList();
    }

    private static IEnumerable<ToolCall> ReadCall(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("name", out var name)
            || name.ValueKind != JsonValueKind.String)
        {
            yield break;
        }

        var hasArguments = element.TryGetProperty("arguments", out var arguments)
            || element.TryGetProperty("parameters", out arguments);
        var toolName = name.GetString() ?? "";
        if (hasArguments && arguments.ValueKind == JsonValueKind.Object && ToolCatalog.Find(toolName) != null)
        {
            yield return new ToolCall(toolName, arguments);
        }
    }

    private static JsonElement ParseTolerant(string json)
    {
        var parsed = TryParse(json);
        return parsed.ValueKind == JsonValueKind.Undefined ? TryParse(EscapeLineBreaks(json)) : parsed;
    }

    private static JsonElement TryParse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>Models put real line breaks inside JSON strings, which JSON does not allow.</summary>
    private static string EscapeLineBreaks(string json)
    {
        var builder = new StringBuilder(json.Length + 16);
        var isInsideString = false;
        var isEscaped = false;
        foreach (var symbol in json)
        {
            if (symbol == '"' && !isEscaped)
            {
                isInsideString = !isInsideString;
            }

            isEscaped = symbol == '\\' && !isEscaped;
            builder.Append(isInsideString ? Escape(symbol) : symbol.ToString());
        }

        return builder.ToString();
    }

    private static string Escape(char symbol) => symbol switch
    {
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        _ => symbol.ToString(),
    };

    [GeneratedRegex(@"<tool_call>\s*(.*?)\s*(?:</tool_call>|$)", RegexOptions.Singleline)]
    private static partial Regex TaggedPattern();

    [GeneratedRegex(@"```(?:json|tool_call)?[ \t]*\r?\n(.*?)\r?\n?```", RegexOptions.Singleline)]
    private static partial Regex FencedPattern();
}
