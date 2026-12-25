using System.Collections.Concurrent;
using Slop.Core.Common;
using Slop.Core.Settings;

namespace Slop.Core.Agent;

public enum PermissionDecision
{
    Deny,
    AllowOnce,
    AllowForChat,
}

public sealed record PermissionRequest
{
    public required string Id { get; init; }
    public required string ChatId { get; init; }
    public required string ToolName { get; init; }
    public required string Title { get; init; }
    public required string Target { get; init; }
    public PreviewKind PreviewKind { get; init; }
    public string Preview { get; init; } = "";
    public string Warning { get; init; } = "";
    public bool CanAllowForChat { get; init; }
}

/// <summary>Stands between the model and the computer: every action passes here before it runs.</summary>
public sealed class PermissionBroker(SettingsStore settings, Action<PermissionRequest> ask)
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<PermissionDecision>> _pending = new();
    private readonly ConcurrentDictionary<(string ChatId, string Scope), bool> _allowedForChat = new();

    public async Task<bool> IsAllowedAsync(string chatId, PreparedAction action, CancellationToken cancellationToken)
    {
        var policy = PolicyFor(action.ToolName);
        if (policy == ToolPolicy.Deny)
        {
            return false;
        }

        // Paths outside the working folder are confirmed every time, whatever was allowed before.
        if (!action.IsOutsideWorkspace)
        {
            if (policy == ToolPolicy.Allow || _allowedForChat.ContainsKey((chatId, action.PermissionScope)))
            {
                return true;
            }
        }

        var decision = await AskAsync(chatId, action, cancellationToken);
        if (decision == PermissionDecision.AllowForChat && !action.IsOutsideWorkspace)
        {
            _allowedForChat[(chatId, action.PermissionScope)] = true;
        }

        return decision != PermissionDecision.Deny;
    }

    public void Respond(string requestId, PermissionDecision decision)
    {
        if (!_pending.TryRemove(requestId, out var answer))
        {
            throw new UserException("Этот запрос уже закрыт.");
        }

        answer.TrySetResult(decision);
    }

    private ToolPolicy PolicyFor(string toolName)
    {
        var tool = ToolCatalog.Find(toolName);
        var policy = settings.Current.Preferences.ToolPolicies.GetValueOrDefault(toolName, tool?.DefaultPolicy ?? ToolPolicy.Ask);
        var canAlwaysAllow = tool?.CanAlwaysAllow ?? false;
        return policy == ToolPolicy.Allow && !canAlwaysAllow ? ToolPolicy.Ask : policy;
    }

    private async Task<PermissionDecision> AskAsync(string chatId, PreparedAction action, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var answer = new TaskCompletionSource<PermissionDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            ask(new PermissionRequest
            {
                Id = id,
                ChatId = chatId,
                ToolName = action.ToolName,
                Title = action.Title,
                Target = action.Target,
                PreviewKind = action.PreviewKind,
                Preview = action.Preview,
                Warning = action.Warning,
                CanAllowForChat = !action.IsOutsideWorkspace,
            });
            return await answer.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }
}
