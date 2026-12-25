using System.Diagnostics;
using Slop.Core.Common;

namespace Slop.Core.Agent;

public sealed record Ide(string Id, string Name, string ExecutablePath);

/// <summary>Finds installed code editors and opens files in them.</summary>
public sealed class IdeLocator
{
    private const int MaxLevelsUp = 4;

    private static readonly (string Id, string Name, string Command, string Executable, string Folder)[] CodeEditors =
    [
        ("vscode", "Visual Studio Code", "code.cmd", "Code.exe", "Microsoft VS Code"),
        ("cursor", "Cursor", "cursor.cmd", "Cursor.exe", "cursor"),
        ("windsurf", "Windsurf", "windsurf.cmd", "Windsurf.exe", "Windsurf"),
        ("vscodium", "VSCodium", "codium.cmd", "VSCodium.exe", "VSCodium"),
    ];

    private static readonly (string Id, string Name, string Executable)[] JetBrainsEditors =
    [
        ("rider", "Rider", "rider64.exe"),
        ("idea", "IntelliJ IDEA", "idea64.exe"),
        ("webstorm", "WebStorm", "webstorm64.exe"),
        ("pycharm", "PyCharm", "pycharm64.exe"),
        ("goland", "GoLand", "goland64.exe"),
        ("clion", "CLion", "clion64.exe"),
    ];

    private readonly Lazy<IReadOnlyList<Ide>> _installed = new(FindInstalled);

    public IReadOnlyList<Ide> Installed => _installed.Value;

    public Ide Choose(string preferredId)
    {
        var preferred = Installed.FirstOrDefault(ide => ide.Id == preferredId);
        return preferred
            ?? Installed.FirstOrDefault()
            ?? throw new UserException("Редактор кода не найден: поддерживаются VS Code, Cursor, Windsurf, VSCodium, Visual Studio и JetBrains.");
    }

    /// <param name="line">Line to show, or 0 for the start of the file.</param>
    public static void Open(Ide ide, string path, int line)
    {
        var startInfo = new ProcessStartInfo(ide.ExecutablePath) { UseShellExecute = false };
        foreach (var argument in ArgumentsFor(ide, path, line))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
    }

    internal static IReadOnlyList<string> ArgumentsFor(Ide ide, string path, int line)
    {
        if (line <= 0)
        {
            return [path];
        }

        if (CodeEditors.Any(editor => editor.Id == ide.Id))
        {
            return ["--goto", $"{path}:{line}"];
        }

        return JetBrainsEditors.Any(editor => editor.Id == ide.Id)
            ? ["--line", line.ToString(), path]
            : ["/Edit", path];
    }

    private static IReadOnlyList<Ide> FindInstalled()
    {
        var found = new List<Ide>();
        foreach (var editor in CodeEditors)
        {
            AddIfFound(found, editor.Id, editor.Name, FindCodeEditor(editor.Command, editor.Executable, editor.Folder));
        }

        foreach (var editor in JetBrainsEditors)
        {
            AddIfFound(found, editor.Id, editor.Name, FindJetBrains(editor.Executable));
        }

        AddIfFound(found, "visualstudio", "Visual Studio", FindVisualStudio());
        return found;
    }

    private static void AddIfFound(List<Ide> found, string id, string name, string path)
    {
        if (path.Length > 0)
        {
            found.Add(new Ide(id, name, path));
        }
    }

    private static string FindCodeEditor(string command, string executable, string folder)
    {
        var standard = ProgramFolders()
            .Select(root => Path.Combine(root, folder, executable))
            .FirstOrDefault(File.Exists);
        if (standard != null)
        {
            return standard;
        }

        // Installed elsewhere: PATH has the launcher script, and the program is a few folders above it.
        var launcherFolder = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(entry => File.Exists(Path.Combine(entry, command)));
        var current = launcherFolder;
        for (var level = 0; level < MaxLevelsUp && current != null; level++)
        {
            var candidate = Path.Combine(current, executable);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
        }

        return "";
    }

    private static string FindJetBrains(string executable) =>
        ProgramFolders()
            .SelectMany(root => new[] { root, Path.Combine(root, "JetBrains") })
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories)
            .Select(folder => Path.Combine(folder, "bin", executable))
            .Where(File.Exists)
            .OrderDescending()
            .FirstOrDefault() ?? "";

    private static string FindVisualStudio()
    {
        var locator = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio",
            "Installer",
            "vswhere.exe");
        if (!File.Exists(locator))
        {
            return "";
        }

        var startInfo = new ProcessStartInfo(locator, "-latest -property productPath")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        using var process = Process.Start(startInfo);
        var path = process?.StandardOutput.ReadToEnd().Trim() ?? "";
        return File.Exists(path) ? path : "";
    }

    private static string[] ProgramFolders() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    ];
}
