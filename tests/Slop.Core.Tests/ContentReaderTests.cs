using Slop.Core.Common;
using Slop.Core.Files;

namespace Slop.Core.Tests;

[TestClass]
public class ContentReaderTests
{
    [TestMethod]
    public void Start_DeletesTemporaryFilesOfInterruptedReading()
    {
        using var data = new TemporaryFolder();
        var sound = data.Write(@"temp\interrupted\sound.wav", "звук");

        using var reader = new ContentReader("", data.Path, new ActivityLog());

        Assert.IsFalse(File.Exists(sound));
    }
}
