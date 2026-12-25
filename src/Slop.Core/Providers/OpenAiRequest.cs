using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Common;

namespace Slop.Core.Providers;

/// <summary>Rewrites a request made for Ollama into the OpenAI format that other services understand.</summary>
internal static class OpenAiRequest
{
    private const string LostResult = "The action was not executed.";

    public static JsonObject From(JsonObject request, string modelId)
    {
        var converted = new JsonObject
        {
            ["model"] = modelId,
            ["messages"] = ConvertMessages(request["messages"] as JsonArray ?? []),
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
        };
        if (request["tools"] != null)
        {
            converted["tools"] = request["tools"]?.DeepClone();
        }

        foreach (var name in new[] { "temperature", "top_p" })
        {
            var value = request["options"]?[name];
            if (value != null)
            {
                converted[name] = value.DeepClone();
            }
        }

        AddThinking(converted, request["think"]);
        return converted;
    }

    private static void AddThinking(JsonObject converted, JsonNode? think)
    {
        if (think == null)
        {
            return;
        }

        var isLevel = think.GetValueKind() == JsonValueKind.String;
        converted["reasoning"] = new JsonObject { [isLevel ? "effort" : "enabled"] = think.DeepClone() };
    }

    private static JsonArray ConvertMessages(JsonArray messages)
    {
        var converted = new JsonArray();

        // Services match a result to its call by number; Ollama relies on the order.
        var waitingCalls = new Queue<string>();
        var callNumber = 0;
        foreach (var message in messages.OfType<JsonObject>())
        {
            var role = TextOf(message, "role");
            if (role != "tool")
            {
                CloseCalls(converted, waitingCalls);
            }

            if (role == "tool")
            {
                converted.Add(ToolResult(waitingCalls.Count > 0 ? waitingCalls.Dequeue() : "", TextOf(message, "content")));
            }
            else if (message["tool_calls"] is JsonArray calls)
            {
                var convertedCalls = new JsonArray();
                foreach (var call in calls.OfType<JsonObject>())
                {
                    var id = $"call_{callNumber++}";
                    waitingCalls.Enqueue(id);
                    convertedCalls.Add(ConvertCall(id, call));
                }

                converted.Add(new JsonObject
                {
                    ["role"] = role,
                    ["content"] = TextOf(message, "content"),
                    ["tool_calls"] = convertedCalls,
                });
            }
            else
            {
                converted.Add(new JsonObject { ["role"] = role, ["content"] = ConvertContent(message) });
            }
        }

        CloseCalls(converted, waitingCalls);
        return converted;
    }

    /// <summary>A call without a result makes services refuse the whole chat. It appears when the user stops the agent.</summary>
    private static void CloseCalls(JsonArray converted, Queue<string> waitingCalls)
    {
        while (waitingCalls.Count > 0)
        {
            converted.Add(ToolResult(waitingCalls.Dequeue(), LostResult));
        }
    }

    private static JsonObject ToolResult(string id, string content) =>
        new() { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = content };

    private static JsonObject ConvertCall(string id, JsonObject call)
    {
        var converted = new JsonObject
        {
            ["id"] = id,
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = call["function"]?["name"]?.DeepClone(),
                ["arguments"] = call["function"]?["arguments"]?.ToJsonString(Json.App) ?? "{}",
            },
        };
        if (call["extra_content"] != null)
        {
            converted["extra_content"] = call["extra_content"]?.DeepClone();
        }

        return converted;
    }

    private static JsonNode ConvertContent(JsonObject message)
    {
        var text = TextOf(message, "content");
        if (message["images"] is not JsonArray images)
        {
            return text;
        }

        var parts = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (var image in images)
        {
            var base64 = image?.GetValue<string>() ?? "";

            // Pictures are stored as PNG or JPEG; base64 of every JPEG starts with "/9j/".
            var type = base64.StartsWith("/9j/", StringComparison.Ordinal) ? "image/jpeg" : "image/png";
            parts.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{type};base64,{base64}" },
            });
        }

        return parts;
    }

    private static string TextOf(JsonObject message, string name) => message[name]?.GetValue<string>() ?? "";
}
