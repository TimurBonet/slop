using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Providers;

namespace Slop.Core.Tests;

[TestClass]
public class ProviderTests
{
    [TestMethod]
    public void Request_ToolResults_AreMatchedToCalls()
    {
        var request = Parse("""
            {
              "messages": [
                { "role": "user", "content": "Посмотри" },
                { "role": "assistant", "content": "", "tool_calls": [
                  { "function": { "name": "first", "arguments": { "path": "a" } } },
                  { "function": { "name": "second", "arguments": {} } }
                ] },
                { "role": "tool", "content": "один" },
                { "role": "user", "content": "Хватит" }
              ],
              "options": { "temperature": 0.5, "num_ctx": 8192 }
            }
            """);

        var converted = OpenAiRequest.From(request, "model-x");

        var messages = converted["messages"]?.AsArray() ?? [];
        var results = messages.Where(message => message?["role"]?.GetValue<string>() == "tool").ToArray();
        var calls = messages[1]?["tool_calls"]?.AsArray() ?? [];
        Assert.HasCount(2, results, "The call without a result has to be closed.");
        Assert.AreEqual(calls[0]?["id"]?.GetValue<string>(), results[0]?["tool_call_id"]?.GetValue<string>());
        Assert.AreEqual(calls[1]?["id"]?.GetValue<string>(), results[1]?["tool_call_id"]?.GetValue<string>());
        Assert.AreEqual("""{"path":"a"}""", calls[0]?["function"]?["arguments"]?.GetValue<string>());
        Assert.AreEqual("user", messages[^1]?["role"]?.GetValue<string>());
        Assert.AreEqual(0.5, converted["temperature"]?.GetValue<double>());
        Assert.IsNull(converted["num_ctx"]);
    }

    [TestMethod]
    public void Stream_ThoughtsInsideAnswer_AreSeparated()
    {
        var stream = new OpenAiStream();
        var thinking = "";
        var content = "";
        foreach (var piece in new[] { "<th", "ink>Думаю", " дальше</thi", "nk>\n\nОтвет", " готов" })
        {
            var chunk = stream.Next(Delta(new JsonObject { ["content"] = piece }));
            thinking += chunk.Message.Thinking;
            content += chunk.Message.Content;
        }

        content += stream.Finish().Message.Content;

        Assert.AreEqual("Думаю дальше", thinking);
        Assert.AreEqual("Ответ готов", content);
    }

    [TestMethod]
    public void Stream_AnswerWithTagInTheMiddle_IsNotTouched()
    {
        var stream = new OpenAiStream();

        var chunk = stream.Next(Delta(new JsonObject { ["content"] = "Тег <think> пишут так" }));

        Assert.AreEqual("Тег <think> пишут так", chunk.Message.Content);
        Assert.AreEqual("", chunk.Message.Thinking);
    }

    [TestMethod]
    public void Stream_ToolCallInPieces_IsAssembled()
    {
        var stream = new OpenAiStream();
        stream.Next(CallDelta("call-1", "read_file", """{"pa"""));
        stream.Next(CallDelta("", "", """th":"a.txt"}"""));

        // Another call with the same number: some services tell calls apart only by id.
        stream.Next(CallDelta("call-2", "list_directory", "не JSON"));

        var calls = stream.Finish().Message.ToolCalls ?? [];

        Assert.HasCount(2, calls);
        Assert.AreEqual("a.txt", calls[0].Function.Arguments.GetProperty("path").GetString());
        Assert.AreEqual("{}", calls[1].Function.Arguments.GetRawText());
    }

    [TestMethod]
    public void OpenRouterModels_PaidOnes_AreHidden()
    {
        var response = JsonElement.Parse("""
            { "data": [
              { "id": "maker/big", "context_length": 100000 },
              { "id": "maker/big:free", "context_length": 65536, "supported_parameters": ["tools", "reasoning"],
                "architecture": { "input_modalities": ["text", "image"], "output_modalities": ["text"] } },
              { "id": "maker/painter:free", "architecture": { "output_modalities": ["image"] } }
            ] }
            """);

        var models = ProviderModelReader.Read(ProviderCatalog.OpenRouter, response);

        Assert.HasCount(1, models);
        Assert.AreEqual("openrouter::maker/big:free", models[0].Name);
        Assert.AreEqual(65536, models[0].ContextLength);
        CollectionAssert.AreEquivalent(new[] { "completion", "tools", "vision", "thinking" }, models[0].Capabilities.ToArray());
    }

    [TestMethod]
    public void GoogleModels_OnlyThoseForChat_AreShown()
    {
        var response = JsonElement.Parse("""
            { "data": [ { "id": "models/gemini-3-flash" }, { "id": "models/text-embedding-004" }, { "id": "models/gemini-3-flash-tts" } ] }
            """);

        var models = ProviderModelReader.Read(ProviderCatalog.Google, response);

        Assert.AreEqual("gemini-3-flash", string.Join(", ", models.Select(model => model.Id)));
    }

    [TestMethod]
    public void ModelScopeModels_FromPaidCompanies_AreHidden()
    {
        var response = JsonElement.Parse("""
            { "data": [ { "id": "deepseek-ai/DeepSeek-V4-Pro" }, { "id": "deepseek-ai/DeepSeek-V4-Pro:auto" }, { "id": "Qwen/Qwen3.8-27B:DashScope" } ] }
            """);

        var models = ProviderModelReader.Read(ProviderCatalog.ModelScope, response);

        Assert.AreEqual("deepseek-ai/DeepSeek-V4-Pro", string.Join(", ", models.Select(model => model.Id)));
    }

    [TestMethod]
    [DataRow("Jan", true)]
    [DataRow("Jan 0.7.2", true)]
    [DataRow("January", false)]
    [DataRow("My Jan", false)]
    public void LocalProgram_IsFoundByName(string installedName, bool isSame) =>
        Assert.AreEqual(isSame, LocalProgramFinder.IsSameProgram(installedName, "Jan"));

    [TestMethod]
    public void Key_IsNotKeptAsPlainText()
    {
        var hidden = KeyProtector.Protect("test-value");

        Assert.DoesNotContain("test-value", hidden);
        Assert.AreEqual("test-value", KeyProtector.Unprotect(hidden));
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)?.AsObject() ?? [];

    private static JsonElement Delta(JsonObject delta)
    {
        var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
        return JsonElement.Parse(data.ToJsonString());
    }

    private static JsonElement CallDelta(string id, string name, string arguments) => Delta(new JsonObject
    {
        ["tool_calls"] = new JsonArray(new JsonObject
        {
            ["index"] = 0,
            ["id"] = id,
            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments },
        }),
    });
}
