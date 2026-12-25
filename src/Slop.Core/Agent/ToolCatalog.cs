using Slop.Core.Knowledge;

namespace Slop.Core.Agent;

/// <summary>All tools models may get: for the computer, for advice and for the knowledge base.</summary>
public static class ToolCatalog
{
    public static IReadOnlyList<ToolDefinition> All { get; } = [.. AgentTools.Definitions, .. AdvisorTool.Definitions, .. KnowledgeTools.Definitions];

    public static ToolDefinition? Find(string name) => All.FirstOrDefault(tool => tool.Name == name);
}
