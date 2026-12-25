namespace Slop.Core.Files;

/// <summary>Rough token count for text that the model has not seen yet.</summary>
public static class TokenEstimator
{
    /// <summary>Typical cost of one picture for vision models.</summary>
    public const int ImageTokens = 1100;

    private const double LatinCharsPerToken = 3.4;
    private const double CyrillicCharsPerToken = 2.6;
    private const double OtherCharsPerToken = 1.2;

    public static int Estimate(string text)
    {
        var latin = 0;
        var cyrillic = 0;
        var other = 0;
        foreach (var symbol in text)
        {
            if (symbol < 128)
            {
                latin++;
            }
            else if (symbol is >= '\u0400' and <= '\u04FF')
            {
                cyrillic++;
            }
            else
            {
                other++;
            }
        }

        return (int)Math.Ceiling((latin / LatinCharsPerToken) + (cyrillic / CyrillicCharsPerToken) + (other / OtherCharsPerToken));
    }
}
