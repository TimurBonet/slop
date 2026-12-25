using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Providers;
using Slop.Core.Settings;

namespace Slop.Core.Agent;

/// <summary>Lets the agent ask a stronger model how to do something. The advice is carried out by the agent itself.</summary>
public sealed class AdvisorTool(ProviderService providers, SettingsStore settings)
{
    public const string Name = "ask_advisor";

    private const string Instructions = """
        You advise another AI agent that works on a user's Windows computer. The agent can run Windows PowerShell commands
        and read and change files; you see only its question. Reply with a short numbered list of steps with exact commands.
        After a step say how to check its result. Prefer safe steps that can be undone and warn about those that cannot.
        If an important fact is missing, say how the agent can find it out. Do not write more than 500 words.
        """;

    public static IReadOnlyList<ToolDefinition> Definitions { get; } =
    [
        new(
            Name,
            "Вопрос модели-советчику",
            "Ask a stronger model how to do something on this computer. It sees neither the chat nor the computer, only your question.",
            ToolArguments.Schema(
                ("question", "string", "What has to be done, what you already know and the exact text of errors. No passwords, keys or personal data", true)),
            false),
    ];

    /// <summary>The user has chosen an advisor, and it is not the model that asks.</summary>
    public bool IsAvailableTo(string model)
    {
        var advisor = settings.Current.Preferences.AdvisorModel;
        return advisor.Length > 0 && advisor != model;
    }

    /// <summary>Shows the exact text before it leaves the computer. Sends nothing yet.</summary>
    public PreparedAction Prepare(JsonElement arguments)
    {
        var question = new ToolArguments(arguments).Text("question").Trim();
        if (question.Length == 0)
        {
            throw new ToolException("The question is empty.");
        }

        var advisor = settings.Current.Preferences.AdvisorModel;
        var service = providers.ServiceOf(advisor);
        var text = $"{question}\n\nWindows {Environment.OSVersion.Version}";
        return new PreparedAction
        {
            ToolName = Name,
            Title = Definitions[0].Title,
            Target = $"{service.Name}: {ProviderModelName.Parse(advisor).ModelId}",
            PreviewKind = PreviewKind.Text,
            Preview = text,
            Warning = service.IsLocal ? "" : "Этот текст уйдёт в интернет. Проверьте, что в нём нет паролей и личных данных.",
            PermissionScope = Name + ":" + advisor,
            ExecuteAsync = token => AskAsync(advisor, text, token),
        };
    }

    private async Task<string> AskAsync(string advisor, string question, CancellationToken cancellationToken)
    {
        var request = new JsonObject
        {
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = Instructions },
                new JsonObject { ["role"] = "user", ["content"] = question }),
        };
        var answer = new StringBuilder();
        await foreach (var chunk in providers.ChatAsync(advisor, request, cancellationToken))
        {
            answer.Append(chunk.Message.Content);
        }

        return answer.Length > 0 ? answer.ToString() : throw new ToolException("The advisor gave no answer.");
    }
}
