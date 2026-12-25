using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Slop.Core.Files;

/// <summary>Opens and saves pictures with the codecs of Windows.</summary>
internal static class PictureFile
{
    private const int BytesPerPixel = 4;

    /// <summary>A scan saved as TIFF may have many pages, other formats have one.</summary>
    public static async IAsyncEnumerable<SoftwareBitmap> ReadPagesAsync(
        Stream file,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream()).AsTask(cancellationToken);

        // Only the first frame of an animation is of interest.
        var pageCount = decoder.DecoderInformation.CodecId == BitmapDecoder.TiffDecoderId ? decoder.FrameCount : 1;
        for (var index = 0u; index < pageCount; index++)
        {
            var frame = await decoder.GetFrameAsync(index).AsTask(cancellationToken);
            var bitmap = await frame.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask(cancellationToken);
            yield return OnWhite(bitmap);
        }
    }

    /// <summary>Shrinks the picture to the size models work with and saves it.</summary>
    public static async Task<byte[]> SaveAsync(SoftwareBitmap bitmap, int maxSide, Guid encoderId, CancellationToken cancellationToken)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(encoderId, stream).AsTask(cancellationToken);
        encoder.SetSoftwareBitmap(bitmap);
        var scale = (double)maxSide / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        if (scale < 1)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, bitmap.PixelWidth * scale);
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, bitmap.PixelHeight * scale);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync().AsTask(cancellationToken);
        stream.Seek(0);
        using var memory = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(memory, cancellationToken);
        return memory.ToArray();
    }

    /// <summary>Black text on a transparent background would become black on black.</summary>
    private static SoftwareBitmap OnWhite(SoftwareBitmap bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * BytesPerPixel];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        for (var index = 0; index < pixels.Length; index += BytesPerPixel)
        {
            var missing = (byte)(255 - pixels[index + 3]);
            if (missing > 0)
            {
                pixels[index] += missing;
                pixels[index + 1] += missing;
                pixels[index + 2] += missing;
                pixels[index + 3] = 255;
            }
        }

        bitmap.CopyFromBuffer(pixels.AsBuffer());
        return bitmap;
    }
}
