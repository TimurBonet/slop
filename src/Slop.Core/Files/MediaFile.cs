using System.Runtime.InteropServices;
using Slop.Core.Common;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Slop.Core.Files;

/// <summary>Takes the sound and single frames out of recordings with the codecs of Windows.</summary>
internal static class MediaFile
{
    private const int MaxFrames = 6;
    private const int FrameSide = 960;
    private const uint SpeechSampleRate = 16000;
    private const uint SpeechBits = 16;
    private static readonly TimeSpan ShortestStep = TimeSpan.FromSeconds(5);

    /// <summary>Speech recognition accepts only this form of sound: WAV, 16 kHz, one channel.</summary>
    /// <returns>False when there is no sound in the file.</returns>
    public static async Task<bool> SaveSoundAsync(string path, string wavPath, CancellationToken cancellationToken)
    {
        if (OpusFile.IsMatch(path))
        {
            await Task.Run(() => OpusFile.SaveSound(path, wavPath, (int)SpeechSampleRate, cancellationToken), cancellationToken);
            return true;
        }

        var source = await OpenAsync(path);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(wavPath));
        var target = await folder.CreateFileAsync(Path.GetFileName(wavPath), CreationCollisionOption.ReplaceExisting);
        var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium);
        profile.Audio = AudioEncodingProperties.CreatePcm(SpeechSampleRate, 1, SpeechBits);
        try
        {
            var recorded = await MediaEncodingProfile.CreateFromFileAsync(source).AsTask(cancellationToken);
            if (recorded.Audio == null)
            {
                return false;
            }

            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(source, target, profile).AsTask(cancellationToken);
            if (!prepared.CanTranscode)
            {
                throw NotSupported(path);
            }

            await prepared.TranscodeAsync().AsTask(cancellationToken);
            return true;
        }
        catch (COMException)
        {
            throw NotSupported(path);
        }
    }

    /// <summary>Frames spread evenly over the video.</summary>
    public static async Task<IReadOnlyList<(string Time, SoftwareBitmap Frame)>> ReadFramesAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var clip = await MediaClip.CreateFromFileAsync(await OpenAsync(path)).AsTask(cancellationToken);
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            var count = Math.Clamp((int)(clip.OriginalDuration / ShortestStep), 1, MaxFrames);
            var times = Enumerable.Range(0, count).Select(index => clip.OriginalDuration * ((index + 0.5) / count)).ToArray();
            var pictures = await composition
                .GetThumbnailsAsync(times, FrameSide, 0, VideoFramePrecision.NearestFrame)
                .AsTask(cancellationToken);
            var frames = new List<(string, SoftwareBitmap)>();
            foreach (var (time, picture) in times.Zip(pictures))
            {
                using (picture)
                {
                    var decoder = await BitmapDecoder.CreateAsync(picture).AsTask(cancellationToken);
                    var frame = await decoder
                        .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                        .AsTask(cancellationToken);
                    frames.Add((FormatTime(time), frame));
                }
            }

            return frames;
        }
        catch (COMException)
        {
            throw NotSupported(path);
        }
    }

    public static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"mm\:ss");

    private static async Task<StorageFile> OpenAsync(string path) => await StorageFile.GetFileFromPathAsync(path);

    private static UserException NotSupported(string path) =>
        new($"«{Path.GetFileName(path)}»: в Windows нет кодека для этой записи. Сохраните её как MP3, M4A или MP4.");
}
