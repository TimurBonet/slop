using Slop.Core.Agent;
using Slop.Core.Settings;

namespace Slop.Core.Tests;

[TestClass]
public class PermissionBrokerTests
{
    public required TestContext TestContext { get; init; }

    [TestMethod]
    public async Task Ask_IsDefaultForEveryTool()
    {
        using var data = new TemporaryFolder();
        foreach (var tool in AgentTools.Definitions)
        {
            var harness = new Harness(data.Path, PermissionDecision.Deny);

            Assert.IsFalse(await harness.Check(Action(tool.Name), TestContext.CancellationToken));
            Assert.AreEqual(1, harness.Questions, tool.Name);
        }
    }

    [TestMethod]
    public async Task AllowForChat_IsNotAskedAgain()
    {
        using var data = new TemporaryFolder();
        var harness = new Harness(data.Path, PermissionDecision.AllowForChat);

        await harness.Check(Action("read_file"), TestContext.CancellationToken);
        await harness.Check(Action("read_file"), TestContext.CancellationToken);

        Assert.AreEqual(1, harness.Questions);
    }

    [TestMethod]
    public async Task AllowForChat_DoesNotCoverPathsOutsideWorkspace()
    {
        using var data = new TemporaryFolder();
        var harness = new Harness(data.Path, PermissionDecision.AllowForChat);

        await harness.Check(Action("read_file"), TestContext.CancellationToken);
        await harness.Check(Action("read_file") with { IsOutsideWorkspace = true }, TestContext.CancellationToken);

        Assert.AreEqual(2, harness.Questions);
    }

    [TestMethod]
    public async Task AlwaysAllowInSettings_DoesNotApplyToCommands()
    {
        using var data = new TemporaryFolder();
        var harness = new Harness(data.Path, PermissionDecision.AllowOnce);
        harness.SetPolicy(AgentTools.RunCommand, ToolPolicy.Allow);
        harness.SetPolicy("read_file", ToolPolicy.Allow);

        await harness.Check(Action(AgentTools.RunCommand), TestContext.CancellationToken);
        await harness.Check(Action("read_file"), TestContext.CancellationToken);

        Assert.AreEqual(1, harness.Questions);
    }

    [TestMethod]
    public async Task DenyInSettings_RejectsWithoutQuestion()
    {
        using var data = new TemporaryFolder();
        var harness = new Harness(data.Path, PermissionDecision.AllowOnce);
        harness.SetPolicy("write_file", ToolPolicy.Deny);

        Assert.IsFalse(await harness.Check(Action("write_file"), TestContext.CancellationToken));
        Assert.AreEqual(0, harness.Questions);
    }

    private static PreparedAction Action(string tool) => new()
    {
        ToolName = tool,
        Title = tool,
        Target = "target",
        PermissionScope = tool,
        ExecuteAsync = _ => Task.FromResult(""),
    };

    private sealed class Harness
    {
        private readonly SettingsStore _settings;
        private readonly PermissionBroker _broker;

        public Harness(string dataFolder, PermissionDecision decision)
        {
            _settings = new SettingsStore(dataFolder);
            _broker = new PermissionBroker(_settings, request =>
            {
                Questions++;
                Respond(request.Id, decision);
            });
        }

        public int Questions { get; private set; }

        public void SetPolicy(string tool, ToolPolicy policy)
        {
            var preferences = _settings.Current.Preferences;
            _settings.SavePreferences(preferences with
            {
                ToolPolicies = new Dictionary<string, ToolPolicy>(preferences.ToolPolicies) { [tool] = policy },
            });
        }

        public Task<bool> Check(PreparedAction action, CancellationToken cancellationToken) =>
            _broker.IsAllowedAsync("chat", action, cancellationToken);

        private void Respond(string id, PermissionDecision decision) => _broker.Respond(id, decision);
    }
}
