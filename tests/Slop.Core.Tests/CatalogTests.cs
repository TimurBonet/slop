using Slop.Core.Catalog;
using Slop.Core.Common;

namespace Slop.Core.Tests;

[TestClass]
public class CatalogTests
{
    [TestMethod]
    public void ParseLibrary_ReadsCardsAndSkipsCloudOnly()
    {
        const string Html = """
            <ul><li class="x"><a href="/library/gemma3" class="g"><h2><span class="t">gemma3</span></h2>
            <p class="d">Runs on a single GPU &amp; more.</p><span class="c">vision</span><span class="c">4b</span><span class="c">12b</span>
            <span class="flex"><span >42.9M</span> <span class="h">&nbsp;Pulls</span></span><span title="Oct 9, 2026 3:09 PM UTC"></span></a></li>
            <li><a href="/library/big-cloud"><span>big-cloud</span><p>Remote</p><span>cloud</span></a></li></ul>
            """;

        var models = ModelCatalog.ParseLibrary(Html);

        Assert.HasCount(1, models);
        Assert.AreEqual("gemma3", models[0].Name);
        Assert.AreEqual("Runs on a single GPU & more.", models[0].Description);
        CollectionAssert.AreEqual(new[] { "4b", "12b" }, models[0].Sizes.ToArray());
        CollectionAssert.AreEqual(new[] { "vision" }, models[0].Capabilities.ToArray());
        Assert.AreEqual("42.9M", models[0].Pulls);
        Assert.AreEqual("Oct 9, 2026", models[0].Updated);
    }

    [TestMethod]
    public void ParseTags_ReadsSizeAndContext()
    {
        const string Html = """
            <a href="/library/qwen3:8b" class="md:hidden flex"><span>qwen3:8b</span><span>500a1f067a9f</span> • 5.2GB • 40K context window • Text, Image input</a>
            <a href="/library/qwen3:cloud" class="md:hidden flex"><span>qwen3:cloud</span> • 256K context window • Text input</a>
            """;

        var tags = ModelCatalog.ParseTags(Html);

        Assert.HasCount(1, tags);
        Assert.AreEqual(new CatalogTag("qwen3:8b", 5_200_000_000, "40K", "Text, Image"), tags[0]);
    }

    [TestMethod]
    [DataRow("qwen3:8b", "https://registry.ollama.ai/v2/library/qwen3/x")]
    [DataRow("someone/model", "https://registry.ollama.ai/v2/someone/model/x")]
    [DataRow("hf.co/bartowski/Llama-3.2-1B-Instruct-GGUF:Q4_K_M", "https://hf.co/v2/bartowski/Llama-3.2-1B-Instruct-GGUF/x")]
    public void ParseReference_BuildsRegistryAddress(string name, string expected)
    {
        Assert.AreEqual(expected, RegistryClient.ParseReference(name).Url("x"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("a b")]
    [DataRow("evil.com/a/b/c")]
    public void ParseReference_InvalidName_IsRejected(string name)
    {
        Assert.ThrowsExactly<UserException>(() => RegistryClient.ParseReference(name));
    }
}
