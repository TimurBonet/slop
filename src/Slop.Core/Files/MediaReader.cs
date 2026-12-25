using System.Runtime.InteropServices;
using System.Text;
using Slop.Core.Common;
using Slop.Core.Speech;
using Windows.Graphics.Imaging;

namespace Slop.Core.Files;

/// <summary>Reads files that need the codecs of Windows. Works only inside the helper process.</summary>
internal sealed class MediaReader(SpeechReader speech)
{
    /// <summary>Models shrink larger pictures anyway.</summary>
    private const int PictureSide = 1600;

    /// <summary>A page with a picture and this little text is a scan with a stamp or a page number.</summary>
    private const int ScanTextLength = 30;

    public Task<FileContent> ReadAsync(string path, string name, IProgress<ReadProgress> progress, CancellationToken cancellationToken) =>
        FileKinds.Of(name) switch
        {
            FileKind.Image => ReadImageAsync(path, name, progress, cancellationToken),
            FileKind.Audio => ReadAudioAsync(path, name, progress, cancellationToken),
            FileKind.Video => ReadVideoAsync(path, name, progress, cancellationToken),
            _ => ReadPdfAsync(path, name, progress, cancellationToken),
        };

    private static async Task<FileContent> ReadImageAsync(
        string path,
        string name,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        progress.Report(new ReadProgress("Распознаю текст", ReadProgress.UnknownPercent));
        var encoderId = Path.GetExtension(name).StartsWith(".j", StringComparison.OrdinalIgnoreCase)
            ? BitmapEncoder.JpegEncoderId
            : BitmapEncoder.PngEncoderId;
        var texts = new List<string>();
        var pictures = new List<Picture>();
        try
        {
            await using var file = SharedFile.Open(path);
            await foreach (var page in PictureFile.ReadPagesAsync(file, cancellationToken))
            {
                using (page)
                {
                    texts.Add(await TextRecognizer.ReadAsync(page, cancellationToken));
                    pictures.Add(await EncodeAsync(page, PictureSide, encoderId, "", cancellationToken));
                }
            }
        }
        catch (COMException)
        {
            throw new UserException($"«{name}»: изображение не открывается.");
        }

        return new FileContent("", string.Join("\n\n", texts.Where(text => text.Length > 0)), pictures);
    }

    private async Task<FileContent> ReadAudioAsync(
        string path,
        string name,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        var text = await speech.ReadAsync(path, progress, cancellationToken);
        return text.Length > 0
            ? new FileContent(text, "", [])
            : throw new UserException($"«{name}»: речи в записи не слышно.");
    }

    private async Task<FileContent> ReadVideoAsync(
        string path,
        string name,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        var text = await speech.ReadAsync(path, progress, cancellationToken);
        progress.Report(new ReadProgress("Беру кадры", ReadProgress.UnknownPercent));
        var pictures = new List<Picture>();
        var pictureText = new StringBuilder();
        var lastText = "";
        foreach (var (time, frame) in await MediaFile.ReadFramesAsync(path, cancellationToken))
        {
            using (frame)
            {
                pictures.Add(await EncodeAsync(frame, PictureSide, BitmapEncoder.JpegEncoderId, time, cancellationToken));
                var frameText = await TextRecognizer.ReadAsync(frame, cancellationToken);
                if (frameText.Length > 0 && frameText != lastText)
                {
                    pictureText.Append($"[{time}]\n{frameText}\n\n");
                    lastText = frameText;
                }
            }
        }

        return text.Length > 0 || pictures.Count > 0
            ? new FileContent(text, pictureText.ToString().TrimEnd(), pictures)
            : throw new UserException($"«{name}»: в видео нет ни речи, ни кадров.");
    }

    private static async Task<FileContent> ReadPdfAsync(
        string path,
        string name,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        var bytes = await SharedFile.ReadAsync(path, cancellationToken);
        var pages = DocumentReader.ReadPdf(name, bytes);
        var scans = pages.Where(page => page.HasPictures && page.Text.Length < ScanTextLength).Select(page => page.Number).ToArray();
        if (scans.Length > 0 && TextRecognizer.IsAvailable())
        {
            var recognized = await PdfScan.ReadAsync(bytes, scans, progress, cancellationToken);
            pages = pages.Select(page => page with { Text = LongerOf(page.Text, recognized.GetValueOrDefault(page.Number, "")) }).ToArray();
        }

        var text = string.Join("\n\n", pages.Where(page => page.Text.Length > 0).Select(page => $"[стр. {page.Number}]\n{page.Text}"));
        if (text.Length > 0)
        {
            return new FileContent(text, "", []);
        }

        throw new UserException(TextRecognizer.IsAvailable()
            ? $"«{name}»: в PDF не нашлось текста."
            : $"«{name}»: это скан, а {TextRecognizer.NotInstalled}.");
    }

    private static string LongerOf(string first, string second) => second.Length > first.Length ? second : first;

    private static async Task<Picture> EncodeAsync(
        SoftwareBitmap bitmap,
        int maxSide,
        Guid encoderId,
        string time,
        CancellationToken cancellationToken)
    {
        var bytes = await PictureFile.SaveAsync(bitmap, maxSide, encoderId, cancellationToken);
        return new Picture(bytes, encoderId == BitmapEncoder.JpegEncoderId ? ".jpg" : ".png", time);
    }
}
