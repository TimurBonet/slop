using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using Slop.Core.Settings;

namespace Slop.Core.Agent;

/// <summary>What the agent can do on this computer. Nothing here runs without the permission check.</summary>
public sealed class AgentTools(IdeLocator ides, SettingsStore settings)
{
    public const string RunCommand = "run_command";

    private const int MaxListed = 300;
    private const int MaxMatches = 200;
    private const int MaxMatchLength = 300;
    private const int DefaultReadLines = 400;
    private const int DefaultTimeoutSeconds = 120;
    private const int MaxTimeoutSeconds = 1800;
    private const long MaxFileBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> SkippedFolders =
        new(StringComparer.OrdinalIgnoreCase) { ".git", ".vs", "node_modules", "bin", "obj", ".venv", "__pycache__" };

    public static IReadOnlyList<ToolDefinition> Definitions { get; } =
    [
        new(
            "list_directory",
            "Просмотр папки",
            "List files and folders. Use \".\" for the working folder.",
            ToolArguments.Schema(("path", "string", "Folder path", true)),
            true),
        new(
            "read_file",
            "Чтение файла",
            "Read a text file. Lines are returned with numbers.",
            ToolArguments.Schema(
                ("path", "string", "File path", true),
                ("start_line", "integer", "First line, from 1", false),
                ("max_lines", "integer", "How many lines to read", false)),
            true),
        new(
            "search_files",
            "Поиск по файлам",
            "Find files by name and optionally by text inside them.",
            ToolArguments.Schema(
                ("path", "string", "Folder to search in", true),
                ("name_pattern", "string", "File name mask such as *.cs", false),
                ("text", "string", "Text to find inside files", false)),
            true),
        new(
            "write_file",
            "Запись файла",
            "Create a file or replace its whole content. To change a part of a file use edit_file.",
            ToolArguments.Schema(
                ("path", "string", "File path", true),
                ("content", "string", "Full new content", true)),
            true),
        new(
            "edit_file",
            "Правка файла",
            "Replace one fragment of a file. old_text must match the file exactly and occur once.",
            ToolArguments.Schema(
                ("path", "string", "File path", true),
                ("old_text", "string", "Fragment to replace, without line numbers", true),
                ("new_text", "string", "New fragment", true)),
            true),
        new(
            RunCommand,
            "Команда в консоли",
            "Run a Windows PowerShell command in the working folder and get its output. The command cannot ask questions.",
            ToolArguments.Schema(
                ("command", "string", "PowerShell command", true),
                ("timeout_seconds", "integer", "Time limit, 120 by default", false)),
            false),
        new(
            "open_in_ide",
            "Открыть в IDE",
            "Open a file or folder in the user's code editor.",
            ToolArguments.Schema(
                ("path", "string", "File or folder path", true),
                ("line", "integer", "Line to show", false)),
            true),
    ];

    /// <summary>Checks the arguments and describes the action. Changes nothing yet.</summary>
    public PreparedAction Prepare(string name, JsonElement arguments, Workspace workspace)
    {
        var tool = Definitions.FirstOrDefault(item => item.Name == name) ?? throw new ToolException($"Unknown tool: {name}");
        var input = new ToolArguments(arguments);
        if (name == RunCommand)
        {
            return PrepareCommand(tool, input, workspace);
        }

        var path = workspace.Resolve(input.Text("path"));
        var isOutside = !workspace.Contains(path);
        var action = new PreparedAction
        {
            ToolName = name,
            Title = tool.Title,
            Target = workspace.Display(path),
            IsOutsideWorkspace = isOutside,
            Warning = isOutside ? "Путь находится за пределами рабочей папки." : "",
            PermissionScope = name,
            ExecuteAsync = _ => throw new InvalidOperationException("The action has no body."),
        };
        return name switch
        {
            "list_directory" => action with { ExecuteAsync = _ => Task.FromResult(ListDirectory(path)) },
            "read_file" => action with { ExecuteAsync = _ => Task.FromResult(ReadFile(path, input)) },
            "search_files" => action with { ExecuteAsync = token => Task.Run(() => SearchFiles(path, input, token), token) },
            "write_file" => PrepareWrite(action, path, input),
            "edit_file" => PrepareEdit(action, path, input),
            "open_in_ide" => PrepareOpen(action, path, input),
            _ => throw new ToolException($"Unknown tool: {name}"),
        };
    }

    private static PreparedAction PrepareCommand(ToolDefinition tool, ToolArguments input, Workspace workspace)
    {
        var command = input.Text("command");
        var seconds = Math.Clamp(input.Number("timeout_seconds", DefaultTimeoutSeconds), 1, MaxTimeoutSeconds);
        return new PreparedAction
        {
            ToolName = tool.Name,
            Title = tool.Title,
            Target = workspace.Root,
            PreviewKind = PreviewKind.Command,
            Preview = command,
            Warning = CommandRunner.WarningFor(command),

            // Allowing one command says nothing about the next one.
            PermissionScope = tool.Name + ":" + command,
            ExecuteAsync = token => CommandRunner.RunAsync(command, workspace.Root, TimeSpan.FromSeconds(seconds), token),
        };
    }

    private static PreparedAction PrepareWrite(PreparedAction action, string path, ToolArguments input)
    {
        if (Directory.Exists(path))
        {
            throw new ToolException("This path is a folder.");
        }

        var content = input.Text("content");
        var exists = File.Exists(path);
        var current = exists ? ReadText(path) : new TextFile("", new UTF8Encoding(false));
        var updated = current.UsesWindowsLineEndings ? content.ReplaceLineEndings("\r\n") : content;
        return action with
        {
            Title = exists ? "Перезапись файла" : "Создание файла",
            PreviewKind = PreviewKind.Diff,
            Preview = LineDiff.Create(current.Text, updated),
            ExecuteAsync = _ => Task.FromResult(Save(path, exists, current, updated)),
        };
    }

    private static PreparedAction PrepareEdit(PreparedAction action, string path, ToolArguments input)
    {
        if (!File.Exists(path))
        {
            throw new ToolException("File not found.");
        }

        var current = ReadText(path);
        var oldText = input.Text("old_text");
        var newText = input.Text("new_text");
        if (current.UsesWindowsLineEndings)
        {
            oldText = oldText.ReplaceLineEndings("\r\n");
            newText = newText.ReplaceLineEndings("\r\n");
        }

        var position = oldText.Length > 0 ? current.Text.IndexOf(oldText, StringComparison.Ordinal) : -1;
        if (position < 0)
        {
            throw new ToolException("old_text was not found. Read the file and copy the fragment exactly.");
        }

        if (current.Text.IndexOf(oldText, position + 1, StringComparison.Ordinal) >= 0)
        {
            throw new ToolException("old_text occurs more than once. Add neighbouring lines to make it unique.");
        }

        var updated = string.Concat(current.Text.AsSpan(0, position), newText, current.Text.AsSpan(position + oldText.Length));
        return action with
        {
            PreviewKind = PreviewKind.Diff,
            Preview = LineDiff.Create(current.Text, updated),
            ExecuteAsync = _ => Task.FromResult(Save(path, true, current, updated)),
        };
    }

    private PreparedAction PrepareOpen(PreparedAction action, string path, ToolArguments input)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new ToolException("Path not found.");
        }

        var ide = ides.Choose(settings.Current.Preferences.PreferredIde);
        var line = input.Number("line", 0);
        return action with
        {
            Title = "Открыть в " + ide.Name,
            ExecuteAsync = _ =>
            {
                IdeLocator.Open(ide, path, line);
                return Task.FromResult($"Opened in {ide.Name}.");
            },
        };
    }

    /// <summary>The user approved a specific diff, so nothing is written if the file changed meanwhile.</summary>
    private static string Save(string path, bool existed, TextFile approved, string updated)
    {
        if (File.Exists(path) != existed || (existed && ReadText(path).Text != approved.Text))
        {
            throw new ToolException("The file was changed by another program. Read it again.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new ToolException("Invalid path."));
        File.WriteAllText(path, updated, approved.Encoding);
        return "Saved.";
    }

    private static string ListDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new ToolException("Folder not found.");
        }

        var entries = new DirectoryInfo(path)
            .EnumerateFileSystemInfos()
            .OrderBy(entry => entry is FileInfo)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var lines = entries
            .Take(MaxListed)
            .Select(entry => entry is FileInfo file ? $"{file.Name}  ({file.Length} bytes)" : entry.Name + "/")
            .ToList();
        if (entries.Length > MaxListed)
        {
            lines.Add($"... and {entries.Length - MaxListed} more");
        }

        return lines.Count > 0 ? string.Join('\n', lines) : "The folder is empty.";
    }

    private static string ReadFile(string path, ToolArguments input)
    {
        if (!File.Exists(path))
        {
            throw new ToolException("File not found.");
        }

        var lines = ReadText(path).Text.ReplaceLineEndings("\n").Split('\n');
        var start = Math.Max(1, input.Number("start_line", 1));
        var count = Math.Max(1, input.Number("max_lines", DefaultReadLines));
        var selected = lines.Skip(start - 1).Take(count).ToArray();
        var output = new StringBuilder();
        for (var index = 0; index < selected.Length; index++)
        {
            output.Append(start + index).Append(": ").Append(selected[index]).Append('\n');
        }

        var lastLine = start - 1 + selected.Length;
        if (lastLine < lines.Length)
        {
            output.Append($"[{lines.Length - lastLine} more lines, continue with start_line={lastLine + 1}]");
        }

        return output.ToString().TrimEnd();
    }

    private static string SearchFiles(string path, ToolArguments input, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            throw new ToolException("Folder not found.");
        }

        var namePattern = input.OptionalText("name_pattern", "*");
        var text = input.OptionalText("text", "");
        var results = new List<string>();
        foreach (var file in EnumerateFiles(path, namePattern))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetRelativePath(path, file);
            if (text.Length == 0)
            {
                results.Add(name);
            }
            else
            {
                results.AddRange(FindInFile(file, name, text));
            }

            if (results.Count >= MaxMatches)
            {
                results.Add("[too many matches, narrow the search]");
                break;
            }
        }

        return results.Count > 0 ? string.Join('\n', results) : "Nothing found.";
    }

    private static FileSystemEnumerable<string> EnumerateFiles(string root, string namePattern)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
        };
        return new FileSystemEnumerable<string>(root, (ref FileSystemEntry entry) => entry.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory && FileSystemName.MatchesSimpleExpression(namePattern, entry.FileName),
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !SkippedFolders.Contains(entry.FileName.ToString()),
        };
    }

    private static IEnumerable<string> FindInFile(string file, string name, string text)
    {
        string[] lines;
        try
        {
            lines = ReadText(file).Text.ReplaceLineEndings("\n").Split('\n');
        }
        catch (Exception exception) when (exception is ToolException or IOException or UnauthorizedAccessException)
        {
            // Binary, huge or locked files are skipped.
            yield break;
        }

        for (var index = 0; index < lines.Length; index++)
        {
            if (lines[index].Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                var line = lines[index].Trim();
                yield return $"{name}:{index + 1}: {(line.Length > MaxMatchLength ? line[..MaxMatchLength] : line)}";
            }
        }
    }

    private static TextFile ReadText(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
        {
            throw new ToolException("The file is larger than 10 MB.");
        }

        try
        {
            return TextFile.Read(path);
        }
        catch (InvalidDataException)
        {
            throw new ToolException("This is a binary file.");
        }
    }
}
