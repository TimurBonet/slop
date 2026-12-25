using System.Text.Json.Nodes;
using Slop.Core.Agent;
using Slop.Core.Chat;
using Slop.Core.Common;
using Slop.Core.Files;
using Slop.Core.Models;

namespace Slop.Core.Tests;

[TestClass]
public class ChatRequestBuilderTests
{
    [TestMethod]
    [DataRow(AdvisorTool.Name, ToolStatus.Done, "user")]
    [DataRow(AdvisorTool.Name, ToolStatus.Denied, "tool")]
    [DataRow(AgentTools.RunCommand, ToolStatus.Done, "tool")]
    public void Advice_IsFollowedByRequestToAct(string tool, ToolStatus status, string lastRole)
    {
        using var data = new TemporaryFolder();
        using var reader = new ContentReader("", data.Path, new ActivityLog());
        var builder = new ChatRequestBuilder(new AttachmentStore(data.Path, reader));
        var conversation = new Conversation
        {
            Model = "llama3.2:latest",
            IsAgentEnabled = true,
            Messages =
            [
                new ChatMessage { Role = MessageRole.User, Content = "Посчитай файлы" },
                new ChatMessage { Role = MessageRole.Tool, ToolName = tool, ToolStatus = status, Content = "Get-ChildItem" },
            ],
        };

        var request = builder.Build(conversation, new ModelAbilities(["completion", "tools"], []), "", [], AdvisorTool.Definitions);

        var messages = request["messages"]?.AsArray() ?? [];
        Assert.AreEqual(lastRole, messages[^1]?["role"]?.GetValue<string>());
    }
}
