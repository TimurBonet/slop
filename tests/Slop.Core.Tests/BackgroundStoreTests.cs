using Slop.Core.Common;
using Slop.Core.Files;
using Windows.Graphics.Imaging;

namespace Slop.Core.Tests;

[TestClass]
public class BackgroundStoreTests
{
    [TestMethod]
    public async Task AddAsync_LargePicture_SavesSmallerCopy()
    {
        using var folder = new TemporaryFolder();
        var original = await SavePictureAsync(folder, width: 4000, height: 1000);
        var store = new BackgroundStore(folder.Path);

        var fileName = await store.AddAsync(original, CancellationToken.None);

        using var copy = await ReadAsync(Path.Combine(store.Folder, fileName));
        Assert.AreEqual(2560, copy.PixelWidth);
        Assert.AreEqual(640, copy.PixelHeight);
        Assert.IsTrue(File.Exists(original));
    }

    [TestMethod]
    public async Task AddAsync_NotPicture_ExplainsAndKeepsNothing()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("fake.png", "это не рисунок");
        var store = new BackgroundStore(folder.Path);

        await Assert.ThrowsExactlyAsync<UserException>(() => store.AddAsync(path, CancellationToken.None));

        Assert.IsEmpty(Directory.GetFiles(store.Folder));
    }

    [TestMethod]
    public async Task DeleteExcept_LeavesOnlyUsedPicture()
    {
        using var folder = new TemporaryFolder();
        var original = await SavePictureAsync(folder, width: 20, height: 10);
        var store = new BackgroundStore(folder.Path);
        await store.AddAsync(original, CancellationToken.None);
        var used = await store.AddAsync(original, CancellationToken.None);

        store.DeleteExcept(used);

        Assert.AreEqual(used, Path.GetFileName(Directory.GetFiles(store.Folder).Single()));
    }

    private static async Task<string> SavePictureAsync(TemporaryFolder folder, int width, int height)
    {
        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        var path = Path.Combine(folder.Path, "original.png");
        await File.WriteAllBytesAsync(path, await PictureFile.SaveAsync(bitmap, Math.Max(width, height), BitmapEncoder.PngEncoderId, CancellationToken.None));
        return path;
    }

    private static async Task<SoftwareBitmap> ReadAsync(string path)
    {
        await using var file = File.OpenRead(path);
        await foreach (var page in PictureFile.ReadPagesAsync(file, CancellationToken.None))
        {
            return page;
        }

        throw new AssertFailedException("Нет ни одной страницы");
    }
}
