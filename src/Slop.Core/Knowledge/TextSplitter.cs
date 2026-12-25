using System.Text;

namespace Slop.Core.Knowledge;

/// <summary>Cuts a document into fragments small enough to put several of them into a question.</summary>
internal static class TextSplitter
{
    private const int UsualLength = 1200;
    private const int MaxLength = 1800;
    private const int MaxHeadingLevel = 6;

    public static IReadOnlyList<(string Heading, string Text)> Split(string text)
    {
        var fragments = new List<(string, string)>();
        var headings = new string[MaxHeadingLevel];
        Array.Fill(headings, "");
        var current = new StringBuilder();

        void Close()
        {
            var fragment = current.ToString().Trim();
            if (fragment.Length > 0)
            {
                fragments.Add((string.Join(" → ", headings.Where(heading => heading.Length > 0)), fragment));
            }

            current.Clear();
        }

        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').SelectMany(CutLongLine))
        {
            var level = HeadingLevel(line);
            if (level > 0)
            {
                Close();
                headings[level - 1] = line[level..].Trim();
                Array.Fill(headings, "", level, MaxHeadingLevel - level);
                continue;
            }

            // An empty line is a good place to cut; without one the fragment ends at the limit.
            var isLongEnough = current.Length >= UsualLength && line.Trim().Length == 0;
            if (isLongEnough || current.Length + line.Length > MaxLength)
            {
                Close();
            }

            current.Append(line).Append('\n');
        }

        Close();
        return fragments;
    }

    /// <summary>Counts "#" at the start of a Markdown heading; 0 for other lines.</summary>
    private static int HeadingLevel(string line)
    {
        var level = line.TakeWhile(symbol => symbol == '#').Count();
        return level > 0 && level <= MaxHeadingLevel && line.Length > level && line[level] == ' ' ? level : 0;
    }

    private static IEnumerable<string> CutLongLine(string line)
    {
        while (line.Length > MaxLength)
        {
            var end = line.LastIndexOfAny(['.', '!', '?', ';', ' '], UsualLength);
            var length = end > 0 ? end + 1 : UsualLength;
            yield return line[..length];
            line = line[length..];
        }

        yield return line;
    }
}
