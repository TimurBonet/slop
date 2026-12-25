using Slop.Core.Agent;

namespace Slop.Core.Tests;

[TestClass]
public class ToolCallParserTests
{
    [TestMethod]
    [DataRow("""{"name": "read_file", "arguments": {"path": "a.txt"}}""")]
    [DataRow("""{"name": "read_file", "parameters": {"path": "a.txt"}}""")]
    [DataRow("<tool_call>\n{\"name\": \"read_file\", \"arguments\": {\"path\": \"a.txt\"}}\n</tool_call>")]
    [DataRow("```json\n{\"name\": \"read_file\", \"arguments\": {\"path\": \"a.txt\"}}\n```")]
    [DataRow("""[{"name": "read_file", "arguments": {"path": "a.txt"}}]""")]
    public void Parse_CallWrittenAsText_IsFound(string reply)
    {
        var parsed = ToolCallParser.Parse(reply);

        Assert.HasCount(1, parsed.Calls);
        Assert.AreEqual("read_file", parsed.Calls[0].Name);
        Assert.AreEqual("a.txt", parsed.Calls[0].Arguments.GetProperty("path").GetString());
        Assert.AreEqual("", parsed.Text);
    }

    [TestMethod]
    public void Parse_TextAroundCall_IsKept()
    {
        var parsed = ToolCallParser.Parse("Сначала посмотрю файл.\n```json\n{\"name\":\"read_file\",\"arguments\":{\"path\":\"a\"}}\n```");

        Assert.HasCount(1, parsed.Calls);
        Assert.AreEqual("Сначала посмотрю файл.", parsed.Text);
    }

    [TestMethod]
    public void Parse_RealLineBreaksInsideString_AreAccepted()
    {
        var parsed = ToolCallParser.Parse("{\"name\":\"write_file\",\"arguments\":{\"path\":\"a\",\"content\":\"один\nдва \\\"три\\\"\"}}");

        Assert.AreEqual("один\nдва \"три\"", parsed.Calls[0].Arguments.GetProperty("content").GetString());
    }

    [TestMethod]
    [DataRow("Обычный ответ без вызовов")]
    [DataRow("```json\n{\"name\": \"Иван\", \"age\": 5}\n```")]
    [DataRow("""{"name": "format_disk", "arguments": {}}""")]
    [DataRow("```csharp\nvar a = 1;\n```")]
    public void Parse_OrdinaryText_IsNotChanged(string reply)
    {
        var parsed = ToolCallParser.Parse(reply);

        Assert.IsEmpty(parsed.Calls);
        Assert.AreEqual(reply, parsed.Text);
    }
}
