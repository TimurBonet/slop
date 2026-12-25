namespace Slop.Core.Common;

public static class AtomicFile
{
    /// <summary>Writes to a temporary file first, so a crash never leaves a half-written file.</summary>
    public static void WriteAllText(string path, string content)
    {
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, content);
        File.Move(temporaryPath, path, overwrite: true);
    }
}
