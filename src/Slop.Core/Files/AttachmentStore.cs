using System.Text.Json.Serialization;

namespace Slop.Core.Files;

/// <param name="Time">Place of the frame in the video; empty for a picture.</param>
public sealed record AttachedPicture(string FileName, string Time);

public sealed record Attachment
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public FileKind Kind { get; init; }
    public long SizeBytes { get; init; }

    /// <summary>File with the text of a document or the speech of a recording; empty for a picture.</summary>
    public string TextFileName { get; init; } = "";
    public int TextTokens { get; init; }

    /// <summary>The picture itself, pages of a scan or frames of a video: for models that can see.</summary>
    public IReadOnlyList<AttachedPicture> Pictures { get; init; } = [];
    public int PictureTokens { get; init; }

    /// <summary>File with the text recognized in the pictures: for models that cannot see.</summary>
    public string PictureTextFileName { get; init; } = "";
    public int PictureTextTokens { get; init; }

    /// <summary>The only file of an attachment in chats of version 1.0; <see cref="Upgrade"/> moves it to the fields above.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? FileName { get; init; }

    /// <summary>Size of <see cref="FileName"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Tokens { get; init; }

    internal IEnumerable<string> AllFileNames =>
        Pictures.Select(picture => picture.FileName).Append(TextFileName).Append(PictureTextFileName).Where(name => name.Length > 0);

    internal Attachment Upgrade()
    {
        if (FileName == null)
        {
            return this;
        }

        var current = this with { FileName = null, Tokens = 0 };
        return Kind == FileKind.Image
            ? current with { Pictures = [new AttachedPicture(FileName, "")], PictureTokens = Tokens }
            : current with { TextFileName = FileName, TextTokens = Tokens };
    }
}

/// <summary>Keeps attached files next to the chats: text already extracted, pictures ready for models.</summary>
public sealed class AttachmentStore
{
    private readonly ContentReader _reader;

    public AttachmentStore(string dataFolder, ContentReader reader)
    {
        _reader = reader;
        Folder = Path.Combine(dataFolder, "attachments");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    /// <param name="path">Where the file is now; it is only read.</param>
    public async Task<Attachment> AddAsync(string name, string path, IProgress<ReadProgress> progress, CancellationToken cancellationToken)
    {
        var safeName = Path.GetFileName(name);
        var content = await _reader.ReadAsync(path, safeName, progress, cancellationToken);
        var id = Guid.NewGuid().ToString("N");
        var pictures = content.Pictures
            .Select((picture, index) => new AttachedPicture($"{id}-{index}{picture.Extension}", picture.Time))
            .ToArray();
        foreach (var (picture, file) in content.Pictures.Zip(pictures))
        {
            await File.WriteAllBytesAsync(PathOf(file.FileName), picture.Bytes, cancellationToken);
        }

        return new Attachment
        {
            Id = id,
            Name = safeName,
            Kind = FileKinds.Of(safeName),
            SizeBytes = new FileInfo(path).Length,
            TextFileName = SaveText(id + ".txt", content.Text),
            TextTokens = TokenEstimator.Estimate(content.Text),
            Pictures = pictures,
            PictureTokens = pictures.Length * TokenEstimator.ImageTokens,
            PictureTextFileName = SaveText(id + "-picture.txt", content.PictureText),
            PictureTextTokens = TokenEstimator.Estimate(content.PictureText),
        };
    }

    public string Read(string fileName) => File.ReadAllText(PathOf(fileName));

    public string ReadBase64(string fileName) => Convert.ToBase64String(File.ReadAllBytes(PathOf(fileName)));

    public void Delete(Attachment attachment)
    {
        foreach (var fileName in attachment.AllFileNames)
        {
            File.Delete(PathOf(fileName));
        }
    }

    public void DeleteExcept(IEnumerable<string> usedFileNames)
    {
        var used = usedFileNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(Folder).Where(path => !used.Contains(Path.GetFileName(path))))
        {
            File.Delete(path);
        }
    }

    private string SaveText(string fileName, string text)
    {
        if (text.Length == 0)
        {
            return "";
        }

        File.WriteAllText(PathOf(fileName), text);
        return fileName;
    }

    /// <summary>The name comes back from the UI, so only the last part of it is trusted.</summary>
    private string PathOf(string fileName) => Path.Combine(Folder, Path.GetFileName(fileName));
}
