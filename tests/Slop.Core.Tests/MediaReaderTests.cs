using Slop.Core.Common;
using Slop.Core.Files;
using Slop.Core.Speech;

namespace Slop.Core.Tests;

[TestClass]
public class MediaReaderTests
{
    public required TestContext TestContext { get; init; }

    [TestMethod]
    [DataRow("broken.pdf")]
    [DataRow("broken.png")]
    [DataRow("broken.mp3")]
    [DataRow("broken.mp4")]
    public async Task Read_BrokenFile_IsExplained(string name)
    {
        using var data = new TemporaryFolder();
        var path = data.Write(name, "это не тот формат");
        using var http = new HttpClient();
        using var speech = new SpeechReader(new SpeechModelStore(http, data.Path, new ActivityLog()), "", data.Path);
        var reader = new MediaReader(speech);

        var problem = await Assert.ThrowsExactlyAsync<UserException>(() =>
            reader.ReadAsync(path, name, new DirectProgress<ReadProgress>(_ => { }), TestContext.CancellationToken));

        Assert.Contains(name, problem.Message);
    }
}
