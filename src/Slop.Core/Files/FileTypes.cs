namespace Slop.Core.Files;

public enum FileKind
{
    /// <summary>Everything that is read as text: documents, tables, code.</summary>
    Text,
    Image,
    Audio,
    Video,
}

/// <param name="Percent">Progress of the stage, or <see cref="UnknownPercent"/>.</param>
public sealed record ReadProgress(string Stage, double Percent)
{
    public const double UnknownPercent = -1;
}

/// <param name="Time">Place of the frame in the video; empty for a picture.</param>
internal sealed record Picture(byte[] Bytes, string Extension, string Time);

/// <summary>What a model can get out of a file.</summary>
/// <param name="Text">Text of a document or speech from a recording.</param>
/// <param name="PictureText">Text read from the pictures, for models that cannot see them.</param>
/// <param name="Pictures">The picture itself or frames of a video.</param>
internal sealed record FileContent(string Text, string PictureText, IReadOnlyList<Picture> Pictures);

public static class FileKinds
{
    private static readonly HashSet<string> Images =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif" };

    private static readonly HashSet<string> Audio =
        new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".m4a", ".aac", ".flac", ".wma", ".ogg", ".opus", ".oga", ".amr" };

    private static readonly HashSet<string> Video =
        new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".3gp", ".mpg", ".mpeg", ".mts", ".m2ts" };

    public static FileKind Of(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (Images.Contains(extension))
        {
            return FileKind.Image;
        }

        if (Audio.Contains(extension))
        {
            return FileKind.Audio;
        }

        return Video.Contains(extension) ? FileKind.Video : FileKind.Text;
    }
}
