using Slop.Core.Files;
using Slop.Core.Speech;

namespace Slop.Core.Tests;

[TestClass]
public class SpeechTests
{
    [TestMethod]
    public void Join_MarksTimeEveryHalfMinute()
    {
        var text = SpeechReader.Join(
        [
            new SpeechPhrase(0, 4, "Добрый день."),
            new SpeechPhrase(4, 5, ""),
            new SpeechPhrase(5, 29, "Начинаем."),
            new SpeechPhrase(31, 40, "Первый вопрос."),
        ]);

        Assert.AreEqual("[00:00] Добрый день. Начинаем.\n[00:31] Первый вопрос.", text);
    }

    [TestMethod]
    [DataRow("запись.MP3", FileKind.Audio)]
    [DataRow("ролик.mkv", FileKind.Video)]
    [DataRow("скан.tiff", FileKind.Image)]
    [DataRow("договор.pdf", FileKind.Text)]
    [DataRow("Makefile", FileKind.Text)]
    public void KindOf_IsChosenByExtension(string name, FileKind kind) => Assert.AreEqual(kind, FileKinds.Of(name));
}
