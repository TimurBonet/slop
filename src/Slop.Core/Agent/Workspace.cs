namespace Slop.Core.Agent;

/// <summary>The folder the user gave to the agent.</summary>
public sealed class Workspace(string root)
{
    private readonly string _rootWithSeparator = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;

    public string Root { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    /// <summary>Relative paths are counted from the workspace folder.</summary>
    public string Resolve(string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim(), _rootWithSeparator));
        }
        catch (ArgumentException)
        {
            throw new ToolException($"Invalid path: {path}");
        }

        // Just checking that a network path exists already sends the user's Windows login to that server.
        var isNetworkPath = fullPath.StartsWith(@"\\", StringComparison.Ordinal);
        if (isNetworkPath && !Contains(fullPath))
        {
            throw new ToolException("Network paths are not allowed.");
        }

        return fullPath;
    }

    public bool Contains(string fullPath)
    {
        var isInside = (fullPath + Path.DirectorySeparatorChar).StartsWith(_rootWithSeparator, StringComparison.OrdinalIgnoreCase);
        return isInside && !PassesThroughLink(fullPath);
    }

    public string Display(string fullPath)
    {
        if (!Contains(fullPath))
        {
            return fullPath;
        }

        var relative = Path.GetRelativePath(Root, fullPath);
        return relative == "." ? Root : relative;
    }

    /// <summary>A link inside the folder can lead outside it, so everything behind a link counts as outside.</summary>
    private bool PassesThroughLink(string fullPath)
    {
        var current = fullPath;
        while (current.Length > Root.Length)
        {
            var info = new FileInfo(current);
            var exists = info.Exists || Directory.Exists(current);
            if (exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }

            current = Path.GetDirectoryName(current) ?? "";
        }

        return false;
    }
}
