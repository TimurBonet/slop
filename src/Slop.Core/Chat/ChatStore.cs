using System.Text;
using System.Text.Json;
using Slop.Core.Common;
using Slop.Core.Files;

namespace Slop.Core.Chat;

/// <summary>Chats on disk, one JSON file each. Conversations are immutable, so readers need no locks.</summary>
public sealed class ChatStore
{
    private readonly Lock _lock = new();
    private readonly string _folder;
    private readonly AttachmentStore _attachments;
    private readonly Dictionary<string, Conversation> _conversations = [];

    public ChatStore(string dataFolder, AttachmentStore attachments)
    {
        _folder = Path.Combine(dataFolder, "chats");
        _attachments = attachments;
        Directory.CreateDirectory(_folder);
        var isComplete = Directory.GetFiles(_folder, "*.json").Select(TryLoad).ToArray().All(isLoaded => isLoaded);
        if (isComplete)
        {
            // Files left from edited messages; kept when a damaged chat may still refer to them.
            _attachments.DeleteExcept(_conversations.Values.SelectMany(AttachmentsOf).SelectMany(attachment => attachment.AllFileNames));
        }
    }

    /// <param name="search">Looks in titles and messages; empty returns everything.</param>
    public IReadOnlyList<ConversationSummary> List(string search)
    {
        lock (_lock)
        {
            return _conversations.Values
                .Where(conversation => Matches(conversation, search.Trim()))
                .OrderByDescending(conversation => conversation.IsPinned)
                .ThenByDescending(conversation => conversation.UpdatedAt)
                .Select(conversation => new ConversationSummary(
                    conversation.Id,
                    conversation.Title,
                    conversation.UpdatedAt,
                    conversation.IsPinned,
                    conversation.Model))
                .ToArray();
        }
    }

    public Conversation Get(string id)
    {
        lock (_lock)
        {
            return _conversations.GetValueOrDefault(id) ?? throw new UserException("Чат не найден.");
        }
    }

    public Conversation Add(Conversation conversation)
    {
        lock (_lock)
        {
            return Save(conversation);
        }
    }

    public Conversation Update(string id, Func<Conversation, Conversation> change)
    {
        lock (_lock)
        {
            return Save(change(Get(id)));
        }
    }

    public Conversation AddMessage(string id, ChatMessage message) =>
        Update(id, conversation => conversation with
        {
            Messages = [.. conversation.Messages, message],
            UpdatedAt = DateTimeOffset.Now,
        });

    public Conversation ReplaceMessage(string id, ChatMessage message) =>
        Update(id, conversation => conversation with
        {
            Messages = conversation.Messages.Select(item => item.Id == message.Id ? message : item).ToArray(),
        });

    /// <summary>Removes the message and everything after it.</summary>
    /// <returns>The removed message.</returns>
    public ChatMessage CutFrom(string id, string messageId)
    {
        var removed = Get(id).Messages.FirstOrDefault(message => message.Id == messageId)
            ?? throw new UserException("Сообщение не найдено.");
        Update(id, conversation => conversation with
        {
            Messages = conversation.Messages.TakeWhile(message => message.Id != messageId).ToArray(),
        });
        return removed;
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            var conversation = Get(id);
            _conversations.Remove(id);
            File.Delete(PathOf(id));
            foreach (var attachment in AttachmentsOf(conversation))
            {
                _attachments.Delete(attachment);
            }
        }
    }

    public string ExportMarkdown(string id)
    {
        var conversation = Get(id);
        var builder = new StringBuilder($"# {conversation.Title}\n\n");
        foreach (var message in conversation.Messages)
        {
            switch (message.Role)
            {
                case MessageRole.User:
                    builder.Append($"## Вы\n\n{message.Content}\n\n");
                    foreach (var attachment in message.Attachments)
                    {
                        builder.Append($"- Вложение: {attachment.Name}\n");
                    }

                    break;
                case MessageRole.Assistant when message.Content.Length > 0:
                    builder.Append($"## {message.Model}\n\n{message.Content}\n\n");
                    break;
                case MessageRole.Tool:
                    builder.Append($"> {message.ToolTitle}: {message.ToolTarget}\n\n");
                    break;
            }
        }

        return builder.ToString();
    }

    private static IEnumerable<Attachment> AttachmentsOf(Conversation conversation) =>
        conversation.Messages.SelectMany(message => message.Attachments);

    private static Conversation Upgrade(Conversation conversation) => conversation with
    {
        Messages = conversation.Messages
            .Select(message => message with { Attachments = message.Attachments.Select(attachment => attachment.Upgrade()).ToArray() })
            .ToArray(),
    };

    private static bool Matches(Conversation conversation, string search) =>
        search.Length == 0
        || conversation.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || conversation.Messages.Any(message => message.Content.Contains(search, StringComparison.CurrentCultureIgnoreCase));

    private Conversation Save(Conversation conversation)
    {
        AtomicFile.WriteAllText(PathOf(conversation.Id), JsonSerializer.Serialize(conversation, Json.App));
        _conversations[conversation.Id] = conversation;
        return conversation;
    }

    /// <summary>One damaged chat must not hide the others; its file stays on disk.</summary>
    private bool TryLoad(string path)
    {
        try
        {
            var conversation = JsonSerializer.Deserialize<Conversation>(File.ReadAllText(path), Json.App);
            if (conversation == null)
            {
                return false;
            }

            _conversations[conversation.Id] = Upgrade(conversation);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private string PathOf(string id) => Path.Combine(_folder, id + ".json");
}
