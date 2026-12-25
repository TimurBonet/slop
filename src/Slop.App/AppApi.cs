using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;
using Slop.Core.Agent;
using Slop.Core.Catalog;
using Slop.Core.Chat;
using Slop.Core.Common;
using Slop.Core.Files;
using Slop.Core.Fit;
using Slop.Core.Models;
using Slop.Core.Ollama;
using Slop.Core.Providers;
using Slop.Core.Settings;
using Slop.Core.Speech;

namespace Slop.App;

/// <summary>Everything the page can ask the program to do.</summary>
internal sealed partial class AppApi
{
    private const int KnowledgePreviewTokens = 4000;

    private static readonly object Nothing = new { };

    private readonly AppServices _services;
    private readonly MainWindow _window;
    private readonly Dictionary<string, Func<JsonElement, CancellationToken, Task<object>>> _methods;
    private readonly Dictionary<string, Func<JsonElement, IReadOnlyList<string>, CancellationToken, Task<object>>> _fileMethods;

    /// <summary>Long work the user can cancel, by the name the page gave it.</summary>
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _operations = new();

    public AppApi(AppServices services, MainWindow window)
    {
        _services = services;
        _window = window;
        _methods = new()
        {
            ["app.state"] = (_, token) => GetStateAsync(token),
            ["app.openLink"] = Do<LinkInput>(input => ExternalLink.Open(input.Url)),
            ["app.pickFolder"] = async (_, _) => new { Path = await PickFolderAsync("Рабочая папка агента") },
            ["app.openPageFileSettings"] = Do<NoInput>(_ => OpenPageFileSettings()),
            ["app.cancel"] = Do<OperationInput>(Cancel),
            ["app.log"] = (_, _) => Result(services.Log.Snapshot()),

            ["system.read"] = (_, _) => Result(services.Monitor.Read()),
            ["system.budget"] = async (_, token) => await services.Models.GetBudgetAsync(token),

            ["server.start"] = DoAsync<NoInput>((_, token) => services.Server.EnsureRunningAsync(token)),
            ["server.stop"] = Do<NoInput>(_ => services.Server.Stop()),
            ["server.restart"] = DoAsync<NoInput>((_, token) => services.Server.RestartAsync(token)),
            ["server.install"] = DoAsync<OperationInput>((input, token) => RunAsync(input.OperationId, InstallServerAsync, token)),

            ["models.list"] = async (_, token) => await services.Models.ListAsync(token),
            ["models.on"] = DoAsync<NameInput>((input, token) => services.Models.SwitchOnAsync(input.Name, token)),
            ["models.off"] = DoAsync<NameInput>((input, token) => services.Models.SwitchOffAsync(input.Name, token)),
            ["models.delete"] = DoAsync<NameInput>((input, token) => services.Models.DeleteAsync(input.Name, token)),
            ["models.saveProfile"] = Do<ProfileInput>(input => services.Settings.SaveProfile(input.Name, input.Profile)),
            ["models.import"] = (_, token) => ImportAsync(token),

            ["pull.start"] = Do<NameInput>(input => services.Downloads.Start(input.Name.Trim())),
            ["pull.pause"] = Do<NameInput>(input => services.Downloads.Pause(input.Name)),
            ["pull.dismiss"] = Do<NameInput>(input => services.Downloads.Dismiss(input.Name)),
            ["pull.list"] = (_, _) => Result(services.Downloads.States),

            ["catalog.list"] = WithInput<RefreshInput>(async (input, token) => await services.Catalog.ListAsync(input.Refresh, token)),
            ["catalog.tags"] = WithInput<NameInput>(async (input, token) => await services.Catalog.ListTagsAsync(input.Name, token)),
            ["catalog.inspect"] = WithInput<NameInput>(InspectAsync),

            ["providers.list"] = WithInput<RefreshInput>(async (input, token) => await services.Providers.ListAsync(input.Refresh, token)),
            ["providers.presets"] = (_, _) => Result(ProviderCatalog.Presets),
            ["providers.findLocal"] = async (_, token) => await services.Providers.FindLocalAsync(token),
            ["providers.connect"] = DoAsync<ConnectInput>((input, token) =>
                services.Providers.ConnectAsync(input.Id, input.Name, input.BaseUrl, input.Key, token)),
            ["providers.disconnect"] = Do<ProviderInput>(input => services.Providers.Disconnect(input.Id)),

            ["settings.save"] = Do<Preferences>(SavePreferences),
            ["background.pick"] = DoAsync<NoInput>((_, token) => PickBackgroundAsync(token)),
            ["background.clear"] = Do<NoInput>(_ => SaveBackground("")),

            ["chats.list"] = WithInput<SearchInput>((input, _) => Result(services.Chats.List(input.Search))),
            ["chats.get"] = WithInput<ChatInput>((input, _) => Result(Describe(input.ChatId))),
            ["chats.create"] = WithInput<Conversation>((input, _) => Result(CreateChat(input))),
            ["chats.update"] = WithInput<ChatChangeInput>((input, _) => Result(ChangeChat(input))),
            ["chats.delete"] = Do<ChatInput>(DeleteChat),
            ["chats.export"] = WithInput<ChatInput>((input, _) => ExportAsync(input.ChatId)),

            ["chat.send"] = Do<SendInput>(input => services.Engine.Send(input.ChatId, input.Text, input.Attachments)),
            ["chat.stop"] = Do<ChatInput>(input => services.Engine.Stop(input.ChatId)),
            ["chat.regenerate"] = Do<ChatInput>(input => services.Engine.Regenerate(input.ChatId)),
            ["chat.edit"] = Do<EditInput>(input => services.Engine.Edit(input.ChatId, input.MessageId, input.Text)),

            ["speech.download"] = DoAsync<SpeechInput>((input, token) =>
                RunAsync(input.OperationId, cancellation => DownloadSpeechModelAsync(input.Id, cancellation), token)),
            ["speech.delete"] = Do<SpeechInput>(input => services.SpeechModels.Delete(input.Id)),

            ["knowledge.state"] = (_, _) => Result(services.Knowledge.GetState()),
            ["knowledge.refresh"] = Do<NoInput>(_ => services.Knowledge.RefreshAsync(retryErrors: true)),
            ["knowledge.search"] = WithInput<SearchInput>(async (input, token) =>
                await services.Knowledge.SearchAsync(input.Search, KnowledgePreviewTokens, token)),
            ["knowledge.pickFolder"] = DoAsync<NoInput>((_, _) => PickKnowledgeFolderAsync()),
            ["knowledge.pickFiles"] = DoAsync<NoInput>((_, token) => PickKnowledgeFilesAsync(token)),
            ["knowledge.show"] = Do<KnowledgeInput>(input => ShowInExplorer(input.File)),
            ["knowledge.saveAnswer"] = WithInput<AnswerInput>((input, _) => Result(new { File = SaveAnswer(input) })),

            ["attachments.remove"] = Do<Attachment>(services.Attachments.Delete),

            ["permission.respond"] = Do<PermissionInput>(input => services.Permissions.Respond(input.Id, input.Decision)),
            ["ide.open"] = Do<IdeInput>(OpenInIde),
        };
        _fileMethods = new()
        {
            ["attachments.add"] = (parameters, files, token) => AttachAsync(Read<FileInput>(parameters), files, token),
            ["knowledge.add"] = async (_, files, token) =>
            {
                await services.Knowledge.AddFilesAsync(files, token);
                return Nothing;
            },
        };
    }

    /// <param name="files">Paths of files the user has dropped or picked in the page.</param>
    public Task<object> CallAsync(string method, JsonElement parameters, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (_methods.TryGetValue(method, out var handler))
        {
            return handler(parameters, cancellationToken);
        }

        return _fileMethods.TryGetValue(method, out var fileHandler)
            ? fileHandler(parameters, files, cancellationToken)
            : throw new UserException($"Неизвестный метод: {method}");
    }

    private async Task<object> GetStateAsync(CancellationToken cancellationToken) => new
    {
        Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "",
        _services.Options.DataFolder,
        _services.Options.IsSetupRequested,
        Server = await _services.Server.GetStateAsync(cancellationToken),
        _services.Settings.Current.Preferences,
        _services.Settings.Current.LastModel,
        System = _services.Monitor.Read(),
        Ides = _services.Ides.Installed.Select(ide => new { ide.Id, ide.Name }),
        Tools = ToolCatalog.All.Select(tool => new { tool.Name, tool.Title, tool.CanAlwaysAllow, tool.DefaultPolicy }),
        Speech = _services.SpeechModels.List(),
    };

    private async Task InstallServerAsync(CancellationToken cancellationToken)
    {
        var progress = new DirectProgress<InstallProgress>(state => _services.Publish("install.progress", state));
        await _services.Installer.InstallAsync(progress, cancellationToken);
        await _services.Server.EnsureRunningAsync(cancellationToken);
    }

    private async Task DownloadSpeechModelAsync(string id, CancellationToken cancellationToken)
    {
        var progress = new DirectProgress<SpeechDownloadProgress>(state => _services.Publish("speech.progress", state));
        await _services.SpeechModels.DownloadAsync(id, progress, cancellationToken);

        // Recordings in the knowledge base were waiting for this model.
        _ = _services.Knowledge.RefreshAsync(retryErrors: true);
    }

    private async Task<object> AttachAsync(FileInput input, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        var progress = new DirectProgress<ReadProgress>(state =>
            _services.Publish("attachment.progress", new { input.OperationId, state.Stage, state.Percent }));
        var attachment = new Attachment();
        await RunAsync(
            input.OperationId,
            async cancellation =>
            {
                if (files.Count > 0)
                {
                    attachment = await _services.Attachments.AddAsync(input.Name, files[0], progress, cancellation);
                    return;
                }

                // A picture pasted from the clipboard has no file of its own.
                var temporaryPath = Path.Combine(Path.GetTempPath(), $"slop-{Guid.NewGuid():N}");
                await File.WriteAllBytesAsync(temporaryPath, Convert.FromBase64String(input.Base64), cancellation);
                try
                {
                    attachment = await _services.Attachments.AddAsync(input.Name, temporaryPath, progress, cancellation);
                }
                finally
                {
                    File.Delete(temporaryPath);
                }
            },
            cancellationToken);
        return attachment;
    }

    private async Task RunAsync(string id, Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _operations[id] = cancellation;
        try
        {
            await action(cancellation.Token);
        }
        finally
        {
            _operations.TryRemove(id, out _);
        }
    }

    private void Cancel(OperationInput input)
    {
        if (_operations.TryGetValue(input.OperationId, out var cancellation))
        {
            cancellation.Cancel();
        }
    }

    /// <summary>Opens the Windows dialog where the size of the page file is changed. The app never changes it by itself.</summary>
    private static void OpenPageFileSettings()
    {
        var program = Path.Combine(Environment.SystemDirectory, "SystemPropertiesPerformance.exe");
        using var process = Process.Start(new ProcessStartInfo(program, "/pagefile") { UseShellExecute = true });
    }

    private async Task PickKnowledgeFolderAsync()
    {
        var folder = await PickFolderAsync("Папка базы знаний");
        if (folder.Length > 0)
        {
            _services.Settings.SavePreferences(_services.Settings.Current.Preferences with { KnowledgeFolder = folder });
            _ = _services.Knowledge.RefreshAsync(retryErrors: false);
        }
    }

    private async Task PickKnowledgeFilesAsync(CancellationToken cancellationToken)
    {
        var files = await OnWindowAsync(() =>
        {
            var dialog = new OpenFileDialog { Title = "Добавить в базу знаний", Multiselect = true };
            return dialog.ShowDialog(_window) == true ? dialog.FileNames : [];
        });
        await _services.Knowledge.AddFilesAsync(files, cancellationToken);
    }

    private async Task PickBackgroundAsync(CancellationToken cancellationToken)
    {
        var path = await OnWindowAsync(() =>
        {
            var dialog = new OpenFileDialog { Title = "Рисунок для фона", Filter = "Рисунки|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp" };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : "";
        });
        if (path.Length > 0)
        {
            SaveBackground(await _services.Backgrounds.AddAsync(path, cancellationToken));
        }
    }

    private void SaveBackground(string fileName)
    {
        _services.Settings.SavePreferences(_services.Settings.Current.Preferences with { BackgroundImage = fileName });
        _services.Backgrounds.DeleteExcept(fileName);
    }

    /// <summary>Only shows the file: opening it could start a program someone has put there.</summary>
    private void ShowInExplorer(string file)
    {
        var folder = new Workspace(_services.Knowledge.Folder);
        Directory.CreateDirectory(folder.Root);
        var path = folder.Resolve(file.Length > 0 ? file : ".");
        if (!folder.Contains(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            throw new UserException("Файл не найден: " + path);
        }

        var arguments = path == folder.Root ? $"\"{path}\"" : $"/select,\"{path}\"";
        using var process = Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
    }

    private string SaveAnswer(AnswerInput input)
    {
        var messages = _services.Chats.Get(input.ChatId).Messages;
        var answer = messages.FirstOrDefault(message => message.Id == input.MessageId) ?? throw new UserException("Сообщение не найдено.");
        var question = messages.TakeWhile(message => message.Id != answer.Id).LastOrDefault(message => message.Role == MessageRole.User);
        return _services.Knowledge.SaveNote(
            question == null || question.Content.Length == 0 ? "Ответ модели" : question.Content,
            $"{answer.Content}\n\n_Ответ модели {answer.Model}, {answer.CreatedAt:dd.MM.yyyy}_");
    }

    private async Task<object> InspectAsync(NameInput input, CancellationToken cancellationToken)
    {
        var remote = await _services.Registry.InspectAsync(input.Name, cancellationToken);
        return new InspectResult(
            remote.Name,
            remote.DownloadBytes,
            await _services.Models.EvaluateRemoteAsync(remote, cancellationToken));
    }

    private async Task<object> ImportAsync(CancellationToken cancellationToken)
    {
        var path = await OnWindowAsync(() =>
        {
            var dialog = new OpenFileDialog { Title = "Файл модели", Filter = "Модели GGUF (*.gguf)|*.gguf" };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : "";
        });
        if (path.Length == 0)
        {
            return new { Name = "" };
        }

        var name = NotAllowedInName().Replace(Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), "-").Trim('-', '.');
        await _services.Models.ImportAsync(path, name, cancellationToken);
        return new { Name = name + ":latest" };
    }

    private void SavePreferences(Preferences preferences)
    {
        _services.Settings.SavePreferences(preferences);
        _window.Dispatcher.BeginInvoke(() => _window.ApplyTheme(preferences.Theme));
    }

    private object Describe(string chatId) => new
    {
        Chat = _services.Chats.Get(chatId),
        IsActive = _services.Engine.IsActive(chatId),
    };

    private Conversation CreateChat(Conversation input) =>
        _services.Chats.Add(new Conversation
        {
            Model = input.Model,
            IsAgentEnabled = input.IsAgentEnabled && Directory.Exists(input.WorkspaceFolder),
            IsThinkingEnabled = input.IsThinkingEnabled,
            IsKnowledgeEnabled = input.IsKnowledgeEnabled,
            AsksAdvisorFirst = input.AsksAdvisorFirst,
            WorkspaceFolder = input.WorkspaceFolder,
            SystemPrompt = input.SystemPrompt,
        });

    private Conversation ChangeChat(ChatChangeInput input)
    {
        var isAgentEnabled = input.IsAgentEnabled ?? _services.Chats.Get(input.ChatId).IsAgentEnabled;
        var folder = input.WorkspaceFolder ?? _services.Chats.Get(input.ChatId).WorkspaceFolder;
        if (isAgentEnabled && !Directory.Exists(folder))
        {
            throw new UserException("Для агента нужна рабочая папка.");
        }

        return _services.Chats.Update(input.ChatId, chat => chat with
        {
            Title = input.Title ?? chat.Title,
            IsPinned = input.IsPinned ?? chat.IsPinned,
            Model = input.Model ?? chat.Model,
            SystemPrompt = input.SystemPrompt ?? chat.SystemPrompt,
            IsAgentEnabled = isAgentEnabled,
            IsThinkingEnabled = input.IsThinkingEnabled ?? chat.IsThinkingEnabled,
            IsKnowledgeEnabled = input.IsKnowledgeEnabled ?? chat.IsKnowledgeEnabled,
            AsksAdvisorFirst = input.AsksAdvisorFirst ?? chat.AsksAdvisorFirst,
            WorkspaceFolder = folder,
        });
    }

    private void DeleteChat(ChatInput input)
    {
        if (_services.Engine.IsActive(input.ChatId))
        {
            throw new UserException("Сначала остановите ответ в этом чате.");
        }

        _services.Chats.Delete(input.ChatId);
    }

    private async Task<object> ExportAsync(string chatId)
    {
        var title = string.Join("", _services.Chats.Get(chatId).Title.Split(Path.GetInvalidFileNameChars())).TrimEnd('.', ' ');
        var path = await OnWindowAsync(() =>
        {
            var dialog = new SaveFileDialog { FileName = title.Length > 0 ? title : "Чат", Filter = "Markdown (*.md)|*.md" };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : "";
        });
        if (path.Length > 0)
        {
            await File.WriteAllTextAsync(path, _services.Chats.ExportMarkdown(chatId));
        }

        return new { Path = path };
    }

    private Task<string> PickFolderAsync(string title) => OnWindowAsync(() =>
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(_window) == true ? dialog.FolderName : "";
    });

    private void OpenInIde(IdeInput input)
    {
        var path = new Workspace(input.WorkspaceFolder).Resolve(input.Path);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new UserException("Файл не найден: " + path);
        }

        IdeLocator.Open(_services.Ides.Choose(_services.Settings.Current.Preferences.PreferredIde), path, 0);
    }

    private Task<T> OnWindowAsync<T>(Func<T> action) => _window.Dispatcher.InvokeAsync(action).Task;

    private static Task<object> Result(object value) => Task.FromResult(value);

    private static Func<JsonElement, CancellationToken, Task<object>> WithInput<T>(Func<T, CancellationToken, Task<object>> action) =>
        (parameters, token) => action(Read<T>(parameters), token);

    private static Func<JsonElement, CancellationToken, Task<object>> DoAsync<T>(Func<T, CancellationToken, Task> action) =>
        async (parameters, token) =>
        {
            await action(Read<T>(parameters), token);
            return Nothing;
        };

    private static Func<JsonElement, CancellationToken, Task<object>> Do<T>(Action<T> action) =>
        (parameters, _) =>
        {
            action(Read<T>(parameters));
            return Result(Nothing);
        };

    private static T Read<T>(JsonElement parameters) =>
        parameters.Deserialize<T>(Json.App) ?? throw new UserException("Пустой запрос.");

    [GeneratedRegex("[^a-z0-9._-]+")]
    private static partial Regex NotAllowedInName();

    private sealed record NoInput;

    private sealed record LinkInput(string Url);

    private sealed record NameInput(string Name);

    private sealed record ConnectInput(string Id = "", string Name = "", string BaseUrl = "", string Key = "");

    private sealed record ProviderInput(string Id);

    private sealed record ProfileInput(string Name, ModelProfile Profile);

    private sealed record RefreshInput(bool Refresh);

    private sealed record SearchInput(string Search);

    private sealed record ChatInput(string ChatId);

    private sealed record SendInput(string ChatId, string Text, List<Attachment> Attachments);

    private sealed record EditInput(string ChatId, string MessageId, string Text);

    /// <param name="Base64">Content of a file that has no path; empty for others.</param>
    private sealed record FileInput(string OperationId, string Name, string Base64 = "");

    private sealed record OperationInput(string OperationId);

    private sealed record SpeechInput(string Id, string OperationId = "");

    private sealed record KnowledgeInput(string File);

    private sealed record AnswerInput(string ChatId, string MessageId);

    private sealed record PermissionInput(string Id, PermissionDecision Decision);

    private sealed record IdeInput(string WorkspaceFolder, string Path);

    private sealed record InspectResult(string Name, long DownloadBytes, FitReport Fit);

    /// <summary>Only the fields that are present are changed.</summary>
    private sealed record ChatChangeInput
    {
        public string ChatId { get; init; } = "";
        public string? Title { get; init; }
        public bool? IsPinned { get; init; }
        public string? Model { get; init; }
        public string? SystemPrompt { get; init; }
        public bool? IsAgentEnabled { get; init; }
        public bool? IsThinkingEnabled { get; init; }
        public bool? IsKnowledgeEnabled { get; init; }
        public bool? AsksAdvisorFirst { get; init; }
        public string? WorkspaceFolder { get; init; }
    }
}
