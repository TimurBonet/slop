using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Slop.Core.Ollama;

namespace Slop.Core.Providers;

/// <summary>Collects a streamed answer in the OpenAI format and returns it piece by piece in the Ollama format.</summary>
internal sealed class OpenAiStream
{
    private const string ThinkStart = "<think>";
    private const string ThinkEnd = "</think>";

    private readonly List<PartialCall> _calls = [];
    private readonly Stopwatch _total = Stopwatch.StartNew();
    private readonly Stopwatch _writing = new();
    private readonly StringBuilder _undecided = new();
    private ThinkState _state = ThinkState.Unknown;
    private string _finishReason = "";
    private int _promptTokens;
    private int _answerTokens;

    private enum ThinkState
    {
        /// <summary>The answer has just begun and may still turn out to be thoughts.</summary>
        Unknown,
        Thinking,
        Answering,
    }

    public ChatChunk Next(JsonElement data)
    {
        if (data.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            _promptTokens = NumberOf(usage, "prompt_tokens", _promptTokens);
            _answerTokens = NumberOf(usage, "completion_tokens", _answerTokens);
        }

        var hasChoice = data.TryGetProperty("choices", out var choices)
            && choices.ValueKind == JsonValueKind.Array
            && choices.GetArrayLength() > 0;
        if (!hasChoice)
        {
            return new ChatChunk();
        }

        var choice = choices[0];
        _finishReason = TextOf(choice, "finish_reason", _finishReason);
        if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
        {
            return new ChatChunk();
        }

        _writing.Start();
        CollectCalls(delta);
        var thinking = TextOf(delta, "reasoning", TextOf(delta, "reasoning_content", ""));
        var (content, inlineThinking) = SeparateThoughts(TextOf(delta, "content", ""));
        return new ChatChunk { Message = new ChunkMessage { Content = content, Thinking = thinking + inlineThinking } };
    }

    public ChatChunk Finish() => new()
    {
        Message = new ChunkMessage
        {
            Content = _undecided.ToString(),
            ToolCalls = _calls.Where(call => call.Name.Length > 0).Select(call => call.ToToolCall()).ToList(),
        },
        Done = true,
        DoneReason = _finishReason,
        PromptEvalCount = _promptTokens,
        EvalCount = _answerTokens,
        EvalDuration = Nanoseconds(_writing.Elapsed),
        TotalDuration = Nanoseconds(_total.Elapsed),
    };

    private static long Nanoseconds(TimeSpan time) => (long)time.TotalNanoseconds;

    /// <summary>Some programs send thoughts inside the answer, between &lt;think&gt; and &lt;/think&gt;.</summary>
    private (string Content, string Thinking) SeparateThoughts(string text)
    {
        if (_state == ThinkState.Answering)
        {
            return (text, "");
        }

        _undecided.Append(text);
        var pending = _undecided.ToString();
        if (_state == ThinkState.Unknown)
        {
            var start = pending.TrimStart();
            if (start.Length < ThinkStart.Length && ThinkStart.StartsWith(start, StringComparison.Ordinal))
            {
                return ("", "");
            }

            if (!start.StartsWith(ThinkStart, StringComparison.Ordinal))
            {
                _state = ThinkState.Answering;
                _undecided.Clear();
                return (pending, "");
            }

            _state = ThinkState.Thinking;
            pending = start[ThinkStart.Length..];
        }

        var end = pending.IndexOf(ThinkEnd, StringComparison.Ordinal);
        _undecided.Clear();
        if (end >= 0)
        {
            _state = ThinkState.Answering;
            return (pending[(end + ThinkEnd.Length)..].TrimStart(), pending[..end]);
        }

        // The closing tag may come in parts, so its possible beginning waits for the next piece.
        var tail = pending.LastIndexOf('<');
        var mayBeEnd = tail >= 0 && ThinkEnd.StartsWith(pending[tail..], StringComparison.Ordinal);
        if (!mayBeEnd)
        {
            return ("", pending);
        }

        _undecided.Append(pending, tail, pending.Length - tail);
        return ("", pending[..tail]);
    }

    private void CollectCalls(JsonElement delta)
    {
        if (!delta.TryGetProperty("tool_calls", out var calls) || calls.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var call in calls.EnumerateArray())
        {
            var index = NumberOf(call, "index", 0);
            var id = TextOf(call, "id", "");
            var known = _calls.LastOrDefault(item => item.Index == index);

            // Some services number every call 0 and tell them apart only by id.
            if (known == null || (id.Length > 0 && known.Id.Length > 0 && known.Id != id))
            {
                known = new PartialCall(index, id);
                _calls.Add(known);
            }

            known.Add(call);
        }
    }

    private static string TextOf(JsonElement parent, string name, string fallback) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : fallback;

    private static int NumberOf(JsonElement parent, string name, int fallback) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? (int)value.GetDouble() : fallback;

    /// <summary>A tool call arrives in pieces: the name first, then the arguments a few letters at a time.</summary>
    private sealed class PartialCall(int index, string id)
    {
        private readonly StringBuilder _arguments = new();

        public int Index { get; } = index;

        public string Id { get; } = id;

        public string Name { get; private set; } = "";

        /// <summary>Gemini signs its calls and refuses to continue if the signature is not returned.</summary>
        private string Extra { get; set; } = "";

        public void Add(JsonElement call)
        {
            if (call.TryGetProperty("extra_content", out var extra) && extra.ValueKind == JsonValueKind.Object)
            {
                Extra = extra.GetRawText();
            }

            if (call.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
            {
                Name += TextOf(function, "name", "");
                _arguments.Append(TextOf(function, "arguments", ""));
            }
        }

        public ChunkToolCall ToToolCall() => new()
        {
            Function = new ChunkFunction { Name = Name, Arguments = ParseArguments(_arguments.ToString()) },
            Extra = Extra,
        };

        /// <summary>Broken arguments become empty ones: the tool then tells the model what is missing.</summary>
        private static JsonElement ParseArguments(string text)
        {
            try
            {
                return JsonElement.Parse(text.Length > 0 ? text : "{}");
            }
            catch (JsonException)
            {
                return JsonElement.Parse("{}");
            }
        }
    }
}
