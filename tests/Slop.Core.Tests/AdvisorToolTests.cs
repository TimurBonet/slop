using System.Net;
using System.Text;
using System.Text.Json;
using Slop.Core.Agent;
using Slop.Core.Common;
using Slop.Core.Providers;
using Slop.Core.Settings;

namespace Slop.Core.Tests;

[TestClass]
public class AdvisorToolTests
{
    private const string Advisor = "groq::qwen/qwen3.8-27b";

    public required TestContext TestContext { get; init; }

    [TestMethod]
    public void Advisor_IsOfferedOnlyWhenChosen()
    {
        using var harness = new Harness("https://cloud.example/v1", "");

        Assert.IsTrue(harness.Tool.IsAvailableTo("llama3.2:latest"));
        Assert.IsFalse(harness.Tool.IsAvailableTo(Advisor), "A model must not ask itself.");

        harness.Providers.Disconnect("groq");
        Assert.IsFalse(harness.Tool.IsAvailableTo("llama3.2:latest"), "The service is disconnected.");
    }

    [TestMethod]
    public async Task Question_IsShownBeforeItIsSent()
    {
        using var harness = new Harness("https://cloud.example/v1", "1. Запустите Get-ChildItem");

        var action = harness.Tool.Prepare(Arguments("Как найти дубликаты?"));

        Assert.AreEqual("", harness.Service.LastRequest, "Nothing leaves the computer before the permission.");
        Assert.AreEqual("Groq: qwen/qwen3.8-27b", action.Target);
        Assert.StartsWith("Как найти дубликаты?", action.Preview);
        Assert.Contains("интернет", action.Warning);

        var advice = await action.ExecuteAsync(TestContext.CancellationToken);

        var sent = JsonElement.Parse(harness.Service.LastRequest);
        Assert.AreEqual("1. Запустите Get-ChildItem", advice);
        Assert.AreEqual("qwen/qwen3.8-27b", sent.GetProperty("model").GetString());
        Assert.AreEqual(action.Preview, sent.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [TestMethod]
    public void Question_ToProgramOnThisComputer_HasNoInternetWarning()
    {
        using var harness = new Harness("http://127.0.0.1:1234/v1", "");

        Assert.AreEqual("", harness.Tool.Prepare(Arguments("Как?")).Warning);
    }

    [TestMethod]
    public async Task EmptyAnswer_IsReportedToAgent()
    {
        using var harness = new Harness("https://cloud.example/v1", "");
        var action = harness.Tool.Prepare(Arguments("Как?"));

        await Assert.ThrowsExactlyAsync<ToolException>(() => action.ExecuteAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public void EmptyQuestion_IsNotSent()
    {
        using var harness = new Harness("https://cloud.example/v1", "");

        Assert.ThrowsExactly<ToolException>(() => harness.Tool.Prepare(Arguments("  ")));
    }

    [TestMethod]
    public void Question_InsideWholeCall_IsUnderstood()
    {
        using var harness = new Harness("https://cloud.example/v1", "");
        var arguments = JsonElement.Parse("""{ "type": "function", "function": "ask_advisor", "parameters": { "question": "Как?" } }""");

        Assert.StartsWith("Как?", harness.Tool.Prepare(arguments).Preview);
    }

    private static JsonElement Arguments(string question) => JsonSerializer.SerializeToElement(new { question });

    private sealed class Harness : IDisposable
    {
        private readonly TemporaryFolder _data = new();
        private readonly HttpClient _http;

        public Harness(string address, string answer)
        {
            Service = new FakeService(answer);
            _http = new HttpClient(Service);
            var settings = new SettingsStore(_data.Path);
            settings.SaveProvider(new ProviderSettings { Id = "groq", Name = "Groq", BaseUrl = address });
            settings.SavePreferences(new Preferences { AdvisorModel = Advisor });
            Providers = new ProviderService(_http, settings, new ActivityLog());
            Tool = new AdvisorTool(Providers, settings);
        }

        public FakeService Service { get; }

        public ProviderService Providers { get; }

        public AdvisorTool Tool { get; }

        public void Dispose()
        {
            _http.Dispose();
            _data.Dispose();
        }
    }

    /// <summary>Answers like a cloud with the OpenAI protocol and remembers what it was asked.</summary>
    private sealed class FakeService(string answer) : HttpMessageHandler
    {
        public string LastRequest { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var delta = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = answer } } } });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"data: {delta}\n\ndata: [DONE]\n\n", Encoding.UTF8, "text/event-stream"),
            };
        }
    }
}
