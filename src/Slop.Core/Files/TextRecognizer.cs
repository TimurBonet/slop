using Slop.Core.Common;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Slop.Core.Files;

/// <summary>Reads text from pictures with the recognition built into Windows. Nothing leaves the computer.</summary>
internal static class TextRecognizer
{
    private const string English = "en";

    public const string NotInstalled =
        "в Windows не установлено распознавание текста. Добавьте его: Параметры → Время и язык → Язык → ваш язык → "
        + "Параметры → «Оптическое распознавание символов»";

    /// <returns>Lines of text, or an empty string when there is no text or no recognizer.</returns>
    public static async Task<string> ReadAsync(SoftwareBitmap bitmap, CancellationToken cancellationToken)
    {
        var engine = CreateEngine();
        if (engine == null || Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) > OcrEngine.MaxImageDimension)
        {
            return "";
        }

        var result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken);
        return string.Join('\n', result.Lines.Select(line => line.Text));
    }

    public static bool IsAvailable() => OcrEngine.AvailableRecognizerLanguages.Count > 0;

    /// <summary>
    /// The recognizer of another language also reads English words, but not the other way round:
    /// the English one turned Russian text into Latin letters.
    /// </summary>
    private static OcrEngine? CreateEngine()
    {
        var userLanguages = Windows.System.UserProfile.GlobalizationPreferences.Languages.Select(tag => new Language(tag));
        var language = userLanguages
            .Concat(OcrEngine.AvailableRecognizerLanguages)
            .Where(OcrEngine.IsLanguageSupported)
            .OrderBy(item => item.LanguageTag.StartsWith(English, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        return language == null ? null : OcrEngine.TryCreateFromLanguage(language);
    }
}
