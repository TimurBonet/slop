using Slop.Core.Chat;
using Slop.Core.Common;
using Slop.Core.Files;

namespace Slop.Core.Tests;

[TestClass]
public class ChatStoreTests
{
    [TestMethod]
    public void Open_ChatOfVersion10_KeepsItsFiles()
    {
        using var data = new TemporaryFolder();
        var picture = data.Write(@"attachments\p1.png", "картинка");
        var text = data.Write(@"attachments\t1.txt", "текст");
        var unused = data.Write(@"attachments\old.txt", "от удалённого сообщения");
        data.Write(@"chats\c1.json", """
            {"id":"c1","title":"Старый чат","messages":[{"id":"m1","role":"user","content":"Что здесь?","attachments":[
              {"id":"p1","name":"знак.png","kind":"image","sizeBytes":12,"tokens":1100,"fileName":"p1.png"},
              {"id":"t1","name":"mid.txt","kind":"text","sizeBytes":10,"tokens":5,"fileName":"t1.txt"}]}]}
            """);
        using var reader = new ContentReader("", data.Path, new ActivityLog());

        var chats = new ChatStore(data.Path, new AttachmentStore(data.Path, reader));

        Assert.IsTrue(File.Exists(picture));
        Assert.IsTrue(File.Exists(text));
        Assert.IsFalse(File.Exists(unused));
        var attachments = chats.Get("c1").Messages[0].Attachments;
        Assert.AreEqual("p1.png", attachments[0].Pictures.Single().FileName);
        Assert.AreEqual(1100, attachments[0].PictureTokens);
        Assert.AreEqual("t1.txt", attachments[1].TextFileName);
        Assert.AreEqual(5, attachments[1].TextTokens);
    }
}
