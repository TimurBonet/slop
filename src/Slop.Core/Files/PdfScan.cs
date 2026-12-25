using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Slop.Core.Files;

/// <summary>Draws pages of a PDF and reads the text from the picture.</summary>
internal static class PdfScan
{
    private const double DrawingDpi = 250;
    private const double PageDpi = 96;
    private const double MaxSide = 6000;

    /// <param name="pageNumbers">Pages without their own text, from 1.</param>
    /// <returns>Text by page number.</returns>
    public static async Task<Dictionary<int, string>> ReadAsync(
        byte[] bytes,
        IReadOnlyList<int> pageNumbers,
        IProgress<ReadProgress> progress,
        CancellationToken cancellationToken)
    {
        using var source = new MemoryStream(bytes);
        var document = await PdfDocument.LoadFromStreamAsync(source.AsRandomAccessStream()).AsTask(cancellationToken);
        var texts = new Dictionary<int, string>();
        foreach (var number in pageNumbers)
        {
            progress.Report(new ReadProgress("Распознаю скан", 100.0 * texts.Count / pageNumbers.Count));
            using var page = document.GetPage((uint)(number - 1));
            var scale = Math.Min(DrawingDpi / PageDpi, MaxSide / Math.Max(page.Size.Width, page.Size.Height));
            using var picture = new InMemoryRandomAccessStream();
            var options = new PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale) };
            await page.RenderToStreamAsync(picture, options).AsTask(cancellationToken);
            var decoder = await BitmapDecoder.CreateAsync(picture).AsTask(cancellationToken);
            using var bitmap = await decoder
                .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask(cancellationToken);
            texts[number] = await TextRecognizer.ReadAsync(bitmap, cancellationToken);
        }

        return texts;
    }
}
