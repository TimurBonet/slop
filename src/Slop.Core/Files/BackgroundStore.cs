using System.Runtime.InteropServices;
using Slop.Core.Common;
using Windows.Graphics.Imaging;

namespace Slop.Core.Files;

/// <summary>Keeps the picture the user has chosen for the background of the chat.</summary>
public sealed class BackgroundStore
{
    /// <summary>Enough for a large monitor; a bigger picture would only take video memory away from models.</summary>
    private const int MaxSide = 2560;

    public BackgroundStore(string dataFolder)
    {
        Folder = Path.Combine(dataFolder, "background");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    /// <summary>Saves a copy, so the original file may be moved or deleted later.</summary>
    /// <returns>Name of the copy in <see cref="Folder"/>. It is new every time: the page keeps pictures it has already shown.</returns>
    public async Task<string> AddAsync(string path, CancellationToken cancellationToken)
    {
        var fileName = $"{Guid.NewGuid():N}.jpg";
        try
        {
            await using var file = File.OpenRead(path);
            await foreach (var bitmap in PictureFile.ReadPagesAsync(file, cancellationToken))
            {
                using (bitmap)
                {
                    var bytes = await PictureFile.SaveAsync(bitmap, MaxSide, BitmapEncoder.JpegEncoderId, cancellationToken);
                    await File.WriteAllBytesAsync(Path.Combine(Folder, fileName), bytes, cancellationToken);
                    return fileName;
                }
            }
        }
        catch (COMException exception)
        {
            throw new UserException($"Windows не смогла открыть «{Path.GetFileName(path)}» как рисунок. Подойдут JPG, PNG, BMP, GIF и WebP.", exception);
        }

        throw new UserException($"В файле «{Path.GetFileName(path)}» нет рисунка.");
    }

    /// <summary>Deletes pictures that are not used any more.</summary>
    /// <param name="fileName">The picture in use; empty when there is none.</param>
    public void DeleteExcept(string fileName)
    {
        foreach (var path in Directory.GetFiles(Folder).Where(path => Path.GetFileName(path) != fileName))
        {
            File.Delete(path);
        }
    }
}
