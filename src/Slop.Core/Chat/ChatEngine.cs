using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Agent;
using Slop.Core.Common;
using Slop.Core.Files;
using Slop.Core.Knowledge;
using Slop.Core.Models;
using Slop.Core.Ollama;
using Slop.Core.Providers;
using Slop.Core.Settings;

namespace Slop.Core.Chat;

public sealed record ChatEvent(string ChatId);

public sealed record ChatMessageEvent(string ChatId, ChatMessage Message);

public sealed record ChatDeltaEvent(string ChatId, string MessageId, string Content, string Thinking);

/// <summary>Runs the dialog: sends messages, streams answers, lets the agent use tools.</summary>
public sealed class ChatEngine(
    OllamaClient client,
    ModelService models,
    ProviderService providers,
    ChatStore chats,
    AttachmentStore attachments,
    AgentTools tools,
    KnowledgeBase knowledge,
    PermissionBroker permissions,
    SettingsStore settings,
    Action<string, object> publish)
{
    private const int MaxAgentSteps = 40;
    private const int TitleLength = 60;

    /// <summary>The knowledge base may take a quarter of the context window, but not more than this many tokens.</summary>
    private const int MaxKnowledgeTokens = 4000;
    private const int KnowledgeShare = 4;

    /// <summary>A shorter question, such as "and in March?", is searched for together with the previous one.</summary>
    private const int ShortQuestionLength = 30;

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();
    private readonly ChatRequestBuilder _requests = new(attachments);
    private readonly KnowledgeTools _knowledgeTools = new(knowledge);
    private readonly AdvisorTool _advisor = new(providers, settings);

    public bool IsActive(string chatId) => _active.ContainsKey(chatId);

    public void Send(string chatId, string text, IReadOnlyList<Attachment> files)
    {
        if (text.Trim().Length == 0 && files.Count == 0)
        {
            throw new UserException("Напишите сообщение или приложите файл.");
        }

        Start(chatId, () =>
        {
            var message = new ChatMessage { Role = MessageRole.User, Content = text.Trim(), Attachments = files };
            chats.Update(chatId, conversation => conversation with
            {
                Title = conversation.Title.Length > 0 ? conversation.Title : TitleFor(message),
            });
            chats.AddMessage(chatId, message);
            publish("chat.message", new ChatMessageEvent(chatId, message));
        });
    }

    /// <summary>Answers the last user message again.</summary>
    public void Regenerate(string chatId) =>
        Start(chatId, () =>
        {
            var messages = chats.Get(chatId).Messages;
            var question = messages.LastOrDefault(message => message.Role == MessageRole.User)
                ?? throw new UserException("В чате ещё нет вопроса.");
            var answer = messages.SkipWhile(message => message.Id != question.Id).Skip(1).FirstOrDefault();
            if (answer != null)
            {
                chats.CutFrom(chatId, answer.Id);
            }
        });

    /// <summary>Replaces a question; everything after it is answered again.</summary>
    public void Edit(string chatId, string messageId, string text) =>
        Start(chatId, () =>
        {
            var question = chats.CutFrom(chatId, messageId);
            chats.AddMessage(chatId, question with { Content = text.Trim() });
        });

    public void Stop(string chatId)
    {
        if (_active.TryGetValue(chatId, out var cancellation))
        {
            cancellation.Cancel();
        }
    }

    private void Start(string chatId, Action prepare)
    {
        var cancellation = new CancellationTokenSource();
        if (!_active.TryAdd(chatId, cancellation))
        {
            cancellation.Dispose();
            throw new UserException("Модель ещё отвечает. Дождитесь ответа или остановите его.");
        }

        try
        {
            if (chats.Get(chatId).Model.Length == 0)
            {
                throw new UserException("Выберите модель.");
            }

            prepare();
        }
        catch
        {
            Release(chatId);
            throw;
        }

        publish("chat.started", new ChatEvent(chatId));
        _ = Task.Run(() => RunAsync(chatId, cancellation.Token));
    }

    private async Task RunAsync(string chatId, CancellationToken cancellationToken)
    {
        try
        {
            await AnswerAsync(chatId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user; the part that was written is already saved.
        }
        catch (Exception exception)
        {
            var text = exception is UserException ? exception.Message : "Связь с моделью прервалась: " + exception.Message;
            AddMessage(chatId, new ChatMessage { Role = MessageRole.Assistant, Model = chats.Get(chatId).Model, Error = text });
        }
        finally
        {
            Release(chatId);
            publish("chat.finished", new ChatEvent(chatId));
        }
    }

    private async Task AnswerAsync(string chatId, CancellationToken cancellationToken)
    {
        var model = chats.Get(chatId).Model;
        var target = await PrepareModelAsync(model, cancellationToken);
        AddSampling(target.Options, settings.ProfileFor(model));
        await AddKnowledgeAsync(chatId, target.Options["num_ctx"]?.GetValue<int>() ?? 0, cancellationToken);
        await AskAdvisorFirstAsync(chatId, cancellationToken);

        for (var step = 0; step < MaxAgentSteps; step++)
        {
            var conversation = chats.Get(chatId);
            var request = _requests.Build(conversation, target.Abilities, settings.Current.Preferences.SystemPrompt, target.Options, ToolsFor(conversation));
            var answer = await StreamAnswerAsync(conversation, target.Ask(request, cancellationToken), cancellationToken);
            if (answer.ToolCalls.Count == 0)
            {
                return;
            }

            foreach (var call in answer.ToolCalls)
            {
                await UseToolAsync(conversation, call, cancellationToken);
            }
        }

        throw new UserException($"Агент сделал {MaxAgentSteps} шагов и остановлен. Напишите «продолжай», если он на верном пути.");
    }

    /// <summary>Finds fragments for the last question and keeps them with it, so that the chat does not change later.</summary>
    private async Task AddKnowledgeAsync(string chatId, int numCtx, CancellationToken cancellationToken)
    {
        var conversation = chats.Get(chatId);
        var questions = conversation.Messages.Where(message => message.Role == MessageRole.User).TakeLast(2).ToArray();
        var question = questions[^1];
        var text = question.Content.Length < ShortQuestionLength
            ? string.Join(' ', questions.Select(message => message.Content))
            : question.Content;
        var maxTokens = numCtx > 0 ? Math.Min(numCtx / KnowledgeShare, MaxKnowledgeTokens) : MaxKnowledgeTokens;
        var fragments = conversation.IsKnowledgeEnabled ? await knowledge.SearchAsync(text, maxTokens, cancellationToken) : [];
        if (fragments.Count > 0 || question.Knowledge.Count > 0)
        {
            ReplaceMessage(chatId, question with { Knowledge = fragments });
        }
    }

    /// <summary>
    /// Small models seldom ask by themselves, so if the user wants it, the app asks for them.
    /// In the chat it looks as if the model had used the tool, and it goes on from the advice.
    /// </summary>
    private async Task AskAdvisorFirstAsync(string chatId, CancellationToken cancellationToken)
    {
        var conversation = chats.Get(chatId);
        var question = conversation.Messages.Last(message => message.Role == MessageRole.User).Content;
        var hasAdvisor = ToolsFor(conversation).Any(tool => tool.Name == AdvisorTool.Name);
        if (!conversation.AsksAdvisorFirst || !hasAdvisor || question.Length == 0)
        {
            return;
        }

        var call = new MessageToolCall(AdvisorTool.Name, JsonSerializer.SerializeToElement(new { question }));
        AddMessage(chatId, new ChatMessage { Role = MessageRole.Assistant, Model = conversation.Model, ToolCalls = [call] });
        await UseToolAsync(conversation, call, cancellationToken);
    }

    /// <summary>A local model is switched on first; a model of a service is always ready.</summary>
    private async Task<ChatTarget> PrepareModelAsync(string name, CancellationToken cancellationToken)
    {
        if (ProviderModelName.IsMatch(name))
        {
            var model = await providers.GetModelAsync(name, cancellationToken);
            settings.SaveLastModel(name);
            return new ChatTarget(
                new ModelAbilities(model.Capabilities, model.ThinkValues),
                new JsonObject { ["num_ctx"] = model.ContextLength },
                (request, token) => providers.ChatAsync(name, request, token));
        }

        var options = await models.SwitchOnAsync(name, cancellationToken);
        return new ChatTarget(await models.GetFactsAsync(name, cancellationToken), options, client.ChatAsync);
    }

    private async Task<ChatMessage> StreamAnswerAsync(
        Conversation conversation,
        IAsyncEnumerable<ChatChunk> chunks,
        CancellationToken cancellationToken)
    {
        var message = new ChatMessage { Role = MessageRole.Assistant, Model = conversation.Model };
        AddMessage(conversation.Id, message);

        var content = new StringBuilder();
        var thinking = new StringBuilder();
        var calls = new List<MessageToolCall>();
        ChatMessage Snapshot() => message with { Content = content.ToString(), Thinking = thinking.ToString(), ToolCalls = calls };
        try
        {
            await foreach (var chunk in chunks.WithCancellation(cancellationToken))
            {
                content.Append(chunk.Message.Content);
                thinking.Append(chunk.Message.Thinking);
                calls.AddRange((chunk.Message.ToolCalls ?? []).Select(call => new MessageToolCall(call.Function.Name, call.Function.Arguments, call.Extra)));
                if (chunk.Message.Content.Length > 0 || chunk.Message.Thinking.Length > 0)
                {
                    publish("chat.delta", new ChatDeltaEvent(conversation.Id, message.Id, chunk.Message.Content, chunk.Message.Thinking));
                }

                if (chunk.Done)
                {
                    message = message with { Stats = StatsOf(chunk), IsCut = chunk.DoneReason == "length" };
                }
            }
        }
        catch
        {
            ReplaceMessage(conversation.Id, Snapshot() with { ToolCalls = [], IsStopped = true });
            throw;
        }

        var answer = Snapshot();
        if (calls.Count == 0 && ToolsFor(conversation).Count > 0)
        {
            var parsed = ToolCallParser.Parse(answer.Content);
            answer = answer with
            {
                Content = parsed.Text,
                ToolCalls = parsed.Calls.Select(call => new MessageToolCall(call.Name, call.Arguments)).ToArray(),
            };
        }

        ReplaceMessage(conversation.Id, answer);
        return answer;
    }

    private async Task UseToolAsync(Conversation conversation, MessageToolCall call, CancellationToken cancellationToken)
    {
        var message = new ChatMessage
        {
            Role = MessageRole.Tool,
            ToolName = call.Name,
            ToolTitle = ToolCatalog.Find(call.Name)?.Title ?? call.Name,
            ToolStatus = ToolStatus.Running,
        };
        AddMessage(conversation.Id, message);
        try
        {
            var action = Prepare(conversation, call);
            message = message with { ToolTitle = action.Title, ToolTarget = action.Target, ToolPreview = action.Preview };
            ReplaceMessage(conversation.Id, message);

            var isAllowed = await permissions.IsAllowedAsync(conversation.Id, action, cancellationToken);
            message = isAllowed
                ? message with { Content = await action.ExecuteAsync(cancellationToken), ToolStatus = ToolStatus.Done }
                : message with { Content = "The user declined this action.", ToolStatus = ToolStatus.Denied };
        }
        catch (OperationCanceledException)
        {
            ReplaceMessage(conversation.Id, message with { Content = "Stopped by the user.", ToolStatus = ToolStatus.Failed });
            throw;
        }
        catch (Exception exception) when (exception is ToolException or UserException or IOException or UnauthorizedAccessException)
        {
            message = message with { Content = "Error: " + exception.Message, ToolStatus = ToolStatus.Failed };
        }

        ReplaceMessage(conversation.Id, message);
    }

    /// <summary>Tools the model may use in this chat.</summary>
    private IReadOnlyList<ToolDefinition> ToolsFor(Conversation conversation) =>
    [
        .. conversation.IsAgentEnabled ? AgentTools.Definitions : [],
        .. conversation.IsAgentEnabled && _advisor.IsAvailableTo(conversation.Model) ? AdvisorTool.Definitions : [],
        .. conversation.IsKnowledgeEnabled ? KnowledgeTools.Definitions : [],
    ];

    private PreparedAction Prepare(Conversation conversation, MessageToolCall call)
    {
        if (ToolsFor(conversation).All(tool => tool.Name != call.Name))
        {
            throw new ToolException($"Unknown tool: {call.Name}");
        }

        if (call.Name == AdvisorTool.Name)
        {
            return _advisor.Prepare(call.Arguments);
        }

        return KnowledgeTools.Definitions.Any(tool => tool.Name == call.Name)
            ? _knowledgeTools.Prepare(call.Name, call.Arguments)
            : tools.Prepare(call.Name, call.Arguments, new Workspace(conversation.WorkspaceFolder));
    }

    private void AddMessage(string chatId, ChatMessage message)
    {
        chats.AddMessage(chatId, message);
        publish("chat.message", new ChatMessageEvent(chatId, message));
    }

    private void ReplaceMessage(string chatId, ChatMessage message)
    {
        chats.ReplaceMessage(chatId, message);
        publish("chat.message", new ChatMessageEvent(chatId, message));
    }

    private void Release(string chatId)
    {
        if (_active.TryRemove(chatId, out var cancellation))
        {
            cancellation.Dispose();
        }
    }

    private static void AddSampling(JsonObject options, ModelProfile profile)
    {
        if (profile.Temperature.HasValue)
        {
            options["temperature"] = profile.Temperature.Value;
        }

        if (profile.TopP.HasValue)
        {
            options["top_p"] = profile.TopP.Value;
        }

        if (profile.TopK.HasValue)
        {
            options["top_k"] = profile.TopK.Value;
        }

        if (profile.RepeatPenalty.HasValue)
        {
            options["repeat_penalty"] = profile.RepeatPenalty.Value;
        }
    }

    private static MessageStats StatsOf(ChatChunk chunk)
    {
        var answerSeconds = TimeSpan.FromMicroseconds(chunk.EvalDuration / 1000.0).TotalSeconds;
        var speed = answerSeconds > 0 ? chunk.EvalCount / answerSeconds : 0;
        var totalSeconds = TimeSpan.FromMicroseconds(chunk.TotalDuration / 1000.0).TotalSeconds;
        return new MessageStats(chunk.PromptEvalCount, chunk.EvalCount, speed, totalSeconds);
    }

    private static string TitleFor(ChatMessage message)
    {
        var text = message.Content.Length > 0 ? message.Content : message.Attachments[0].Name;
        var line = text.ReplaceLineEndings("\n").Split('\n')[0].Trim();
        return line.Length > TitleLength ? line[..TitleLength].TrimEnd() + "…" : line;
    }

    /// <summary>The model that answers, wherever it works.</summary>
    /// <param name="Options">Options in the Ollama format, the window size among them.</param>
    private sealed record ChatTarget(
        ModelAbilities Abilities,
        JsonObject Options,
        Func<JsonObject, CancellationToken, IAsyncEnumerable<ChatChunk>> Ask);
}
