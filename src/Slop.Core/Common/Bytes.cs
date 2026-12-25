using System.Globalization;

namespace Slop.Core.Common;

public static class Bytes
{
    public const long Mebibyte = 1024L * 1024;
    public const long Gibibyte = 1024L * Mebibyte;

    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public static string Format(long bytes)
    {
        if (bytes >= Gibibyte)
        {
            return ((double)bytes / Gibibyte).ToString("0.0", Russian) + " ГБ";
        }

        return ((double)bytes / Mebibyte).ToString("0", Russian) + " МБ";
    }

    /// <summary>Context sizes are written the way model cards do: 32768 is "32K".</summary>
    public static string FormatContext(int tokens)
    {
        return tokens % 1024 == 0
            ? $"{tokens / 1024}K"
            : tokens.ToString("N0", Russian);
    }
}
