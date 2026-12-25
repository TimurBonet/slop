using System.Text;

namespace Slop.Core.Agent;

/// <summary>Small line-by-line diff for the confirmation card.</summary>
public static class LineDiff
{
    private const int ContextLines = 3;
    private const int MaxComparedCells = 4_000_000;
    private const int MaxOutputLines = 400;

    public static string Create(string before, string after)
    {
        var oldLines = Split(before);
        var newLines = Split(after);
        var prefix = CommonPrefix(oldLines, newLines);
        var suffix = CommonSuffix(oldLines, newLines, prefix);
        var output = new List<string>();

        foreach (var line in oldLines[Math.Max(0, prefix - ContextLines)..prefix])
        {
            output.Add("  " + line);
        }

        AddChanges(output, oldLines[prefix..^suffix], newLines[prefix..^suffix]);

        var tailStart = oldLines.Length - suffix;
        foreach (var line in oldLines[tailStart..Math.Min(oldLines.Length, tailStart + ContextLines)])
        {
            output.Add("  " + line);
        }

        return Join(output);
    }

    private static void AddChanges(List<string> output, string[] oldLines, string[] newLines)
    {
        if ((long)oldLines.Length * newLines.Length > MaxComparedCells)
        {
            output.AddRange(oldLines.Select(line => "- " + line));
            output.AddRange(newLines.Select(line => "+ " + line));
            return;
        }

        // Longest common subsequence, counted from the end so that the result can be read forwards.
        var lengths = new int[oldLines.Length + 1, newLines.Length + 1];
        for (var i = oldLines.Length - 1; i >= 0; i--)
        {
            for (var j = newLines.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = oldLines[i] == newLines[j]
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var oldIndex = 0;
        var newIndex = 0;
        while (oldIndex < oldLines.Length || newIndex < newLines.Length)
        {
            var hasBoth = oldIndex < oldLines.Length && newIndex < newLines.Length;
            if (hasBoth && oldLines[oldIndex] == newLines[newIndex])
            {
                output.Add("  " + oldLines[oldIndex]);
                oldIndex++;
                newIndex++;
            }
            else if (newIndex == newLines.Length
                || (hasBoth && lengths[oldIndex + 1, newIndex] >= lengths[oldIndex, newIndex + 1]))
            {
                output.Add("- " + oldLines[oldIndex]);
                oldIndex++;
            }
            else
            {
                output.Add("+ " + newLines[newIndex]);
                newIndex++;
            }
        }
    }

    private static string[] Split(string text) =>
        text.Length == 0 ? [] : text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private static int CommonPrefix(string[] first, string[] second)
    {
        var length = 0;
        while (length < first.Length && length < second.Length && first[length] == second[length])
        {
            length++;
        }

        return length;
    }

    private static int CommonSuffix(string[] first, string[] second, int prefix)
    {
        var length = 0;
        while (length < first.Length - prefix && length < second.Length - prefix && first[^(length + 1)] == second[^(length + 1)])
        {
            length++;
        }

        return length;
    }

    private static string Join(List<string> lines)
    {
        var builder = new StringBuilder();
        builder.AppendJoin('\n', lines.Take(MaxOutputLines));
        if (lines.Count > MaxOutputLines)
        {
            builder.Append($"\n… ещё строк: {lines.Count - MaxOutputLines}");
        }

        return builder.ToString();
    }
}
