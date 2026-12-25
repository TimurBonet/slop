using System.Text.Json;
using Slop.Core.Agent;
using Slop.Core.Common;
using Slop.Core.Files;
using Slop.Core.Knowledge;
using Slop.Core.Settings;

namespace Slop.Core.Tests;

[TestClass]
public class KnowledgeTests
{
    private const int EnoughTokens = 4000;

    public required TestContext TestContext { get; init; }

    [TestMethod]
    public async Task Search_OtherFormOfWord_FindsDocument()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);
        data.Write(@"notes\Аренда.md", "# Офис\n\n## Оплата\n\nАрендная плата по договору 47 составляет 85 000 рублей.");
        data.Write(@"notes\Рецепт.txt", "Борщ варят три часа, свёклу кладут в конце.");

        var found = await Search(knowledge, "Сколько платим по договорам аренды?");
        var recipe = await Search(knowledge, "когда класть свеклу");

        Assert.AreEqual("Аренда.md", found[0].File);
        Assert.AreEqual("Офис → Оплата", found[0].Heading);
        Assert.AreEqual("Рецепт.txt", recipe[0].File);
    }

    [TestMethod]
    public async Task Search_QuestionAboutSomethingElse_FindsNothing()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);
        data.Write(@"notes\Аренда.md", "Арендная плата составляет 85 000 рублей в месяц.");

        Assert.IsEmpty(await Search(knowledge, "Напиши стихотворение про осенний месяц и дождь"));
        Assert.IsEmpty(await Search(knowledge, "Привет! Как ты?"));
    }

    [TestMethod]
    public async Task Search_AfterFileChanges_SeesNewContent()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);
        var path = data.Write(@"notes\plan.txt", "Встреча в понедельник");
        Assert.HasCount(1, await Search(knowledge, "встреча"));

        data.Write(@"notes\plan.txt", "Совещание перенесли на вторник");
        Assert.IsEmpty(await Search(knowledge, "встреча"));
        Assert.HasCount(1, await Search(knowledge, "совещание"));

        File.Delete(path);
        Assert.IsEmpty(await Search(knowledge, "совещание"));
    }

    [TestMethod]
    public async Task Search_LongFile_LeavesRoomForOthers()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);
        data.Write(@"notes\big.txt", string.Join("\n\n", Enumerable.Repeat("Сервер nginx отвечает долго. " + new string('а', 1300), 20)));
        data.Write(@"notes\small.txt", "Сервер nginx перезапускают командой restart.");

        var found = await Search(knowledge, "сервер nginx");

        Assert.IsTrue(found.Any(fragment => fragment.File == "small.txt"));
        Assert.IsLessThanOrEqualTo(6, found.Count);
    }

    [TestMethod]
    public async Task Search_CharactersOfQueryLanguage_AreHarmless()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);
        data.Write(@"notes\a.txt", "NEAR AND OR текст");

        Assert.IsEmpty(await Search(knowledge, "\"* ( ^ : - ' ;"));
        Assert.HasCount(1, await Search(knowledge, "\"NEAR* текст\")"));
    }

    [TestMethod]
    public async Task State_UnreadableFile_IsExplained()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);
        data.Write(@"notes\broken.docx", "не документ");
        data.Write(@"notes\empty.txt", " ");

        await knowledge.RefreshAsync(retryErrors: false);

        var files = knowledge.GetState().Files;
        Assert.HasCount(2, files);
        Assert.IsTrue(files.All(file => file.Error.Length > 0 && file.Fragments == 0));
    }

    [TestMethod]
    public async Task SaveNote_SameTitle_KeepsBothNotes()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);

        var first = knowledge.SaveNote("Итоги: март/апрель?", "Первый текст");
        var second = knowledge.SaveNote("Итоги: март/апрель?", "Второй текст");

        Assert.AreEqual("Итоги март апрель.md", first);
        Assert.AreEqual("Итоги март апрель (2).md", second);
        await knowledge.RefreshAsync(retryErrors: false);
        await knowledge.RefreshAsync(retryErrors: false);
        Assert.HasCount(2, await Search(knowledge, "итоги марта"));
    }

    [TestMethod]
    public async Task Tools_SaveAndRead_Work()
    {
        using var data = new TemporaryFolder();
        using var knowledge = Open(data);
        var tools = new KnowledgeTools(knowledge);
        var save = tools.Prepare("save_to_knowledge", JsonElement.Parse("""{ "title": "..\\..\\evil", "text": "Пароль от Wi-Fi лежит в сейфе" }"""));
        Assert.IsEmpty(knowledge.GetState().Files);

        await save.ExecuteAsync(TestContext.CancellationToken);
        await Search(knowledge, "сейф");
        var saved = knowledge.GetState().Files.Single();
        var read = tools.Prepare("read_knowledge", JsonElement.Parse($$"""{ "file": {{JsonSerializer.Serialize(saved.Path)}} }"""));

        Assert.IsTrue(File.Exists(Path.Combine(knowledge.Folder, saved.Path)));
        Assert.Contains("сейфе", await read.ExecuteAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task Index_Damaged_IsBuiltAgain()
    {
        using var data = new TemporaryFolder();
        data.Write("knowledge.db", new string('x', 5000));
        data.Write(@"notes\a.txt", "Важный текст");

        using var knowledge = Open(data);

        Assert.HasCount(1, await Search(knowledge, "важный"));
    }

    [TestMethod]
    public async Task Index_AfterRestart_KeepsFiles()
    {
        using var data = new TemporaryFolder();
        data.Write(@"notes\a.txt", "Важный текст");
        using (var knowledge = Open(data))
        {
            await knowledge.RefreshAsync(retryErrors: false);
        }

        using var reopened = Open(data);

        Assert.AreEqual(1, reopened.GetState().Files.Single().Fragments);
    }

    private static KnowledgeBase Open(TemporaryFolder data)
    {
        var log = new ActivityLog();
        var reader = new ContentReader("", data.Path, log);
        return new KnowledgeBase(data.Path, Path.Combine(data.Path, "notes"), new SettingsStore(data.Path), reader, log);
    }

    private Task<IReadOnlyList<KnowledgeFragment>> Search(KnowledgeBase knowledge, string question) =>
        knowledge.SearchAsync(question, EnoughTokens, TestContext.CancellationToken);
}
