using System.Text.Json;
using Slop.Core.Agent;
using Slop.Core.Settings;

namespace Slop.Core.Knowledge;

/// <summary>Lets a model look into the knowledge base by itself and leave notes for other models.</summary>
public sealed class KnowledgeTools(KnowledgeBase knowledge)
{
    private const string Search = "search_knowledge";
    private const string Read = "read_knowledge";
    private const string Save = "save_to_knowledge";
    private const int SearchTokens = 3000;
    private const int PartLength = 10000;

    public static IReadOnlyList<ToolDefinition> Definitions { get; } =
    [
        new(
            Search,
            "Поиск в базе знаний",
            "Search the user's knowledge base: documents and notes shared by all models. Returns matching fragments with file names.",
            ToolArguments.Schema(("query", "string", "Key words in the language of the documents", true)),
            true) { DefaultPolicy = ToolPolicy.Allow },
        new(
            Read,
            "Чтение из базы знаний",
            "Read a document of the knowledge base found by search_knowledge.",
            ToolArguments.Schema(
                ("file", "string", "File name from the search results", true),
                ("part", "integer", "Part of a long document, from 1", false)),
            true) { DefaultPolicy = ToolPolicy.Allow },
        new(
            Save,
            "Запись в базу знаний",
            "Save a new note to the knowledge base. Use it only when the user asks to remember or save something.",
            ToolArguments.Schema(
                ("title", "string", "Short title", true),
                ("text", "string", "Text of the note in Markdown", true)),
            true),
    ];

    /// <summary>Checks the arguments and describes the action. Changes nothing yet.</summary>
    public PreparedAction Prepare(string name, JsonElement arguments)
    {
        var tool = Definitions.First(item => item.Name == name);
        var input = new ToolArguments(arguments);
        var action = new PreparedAction
        {
            ToolName = name,
            Title = tool.Title,
            Target = "",
            PermissionScope = name,
            ExecuteAsync = _ => throw new InvalidOperationException("The action has no body."),
        };
        switch (name)
        {
            case Search:
                var query = input.Text("query");
                return action with { Target = query, ExecuteAsync = token => SearchAsync(query, token) };
            case Read:
                var file = input.Text("file");
                var part = Math.Max(1, input.Number("part", 1));
                return action with { Target = file, ExecuteAsync = _ => Task.FromResult(ReadPart(file, part)) };
            default:
                var title = input.Text("title");
                var text = input.Text("text");
                return action with
                {
                    Target = KnowledgeBase.NoteName(title) + ".md",
                    PreviewKind = PreviewKind.Diff,
                    Preview = LineDiff.Create("", text),
                    ExecuteAsync = _ => Task.FromResult("Saved as " + knowledge.SaveNote(title, text)),
                };
        }
    }

    private async Task<string> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var fragments = await knowledge.SearchAsync(query, SearchTokens, cancellationToken);
        return fragments.Count > 0
            ? string.Join("\n\n", fragments.Select(fragment => $"[{fragment.File}] {fragment.Heading}\n{fragment.Text}"))
            : "Nothing found. Try other words.";
    }

    private string ReadPart(string file, int part)
    {
        var text = knowledge.ReadFile(file);
        if (text.Length == 0)
        {
            throw new ToolException("There is no such document. Take the name from search_knowledge.");
        }

        var count = ((text.Length - 1) / PartLength) + 1;
        var start = (Math.Min(part, count) - 1) * PartLength;
        var content = text.Substring(start, Math.Min(PartLength, text.Length - start));
        return count > 1 ? $"[part {Math.Min(part, count)} of {count}]\n{content}" : content;
    }
}
