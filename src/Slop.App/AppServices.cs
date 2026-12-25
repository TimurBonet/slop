using System.IO;
using System.Net.Http;
using Slop.Core.Agent;
using Slop.Core.Catalog;
using Slop.Core.Chat;
using Slop.Core.Common;
using Slop.Core.Files;
using Slop.Core.Hardware;
using Slop.Core.Knowledge;
using Slop.Core.Models;
using Slop.Core.Ollama;
using Slop.Core.Providers;
using Slop.Core.Settings;
using Slop.Core.Speech;

namespace Slop.App;

/// <summary>Creates and connects everything the window needs.</summary>
public sealed class AppServices : IDisposable
{
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(3);

    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly ContentReader _reader;

    public AppServices(AppOptions options)
    {
        var dataFolder = options.DataFolder;
        Options = options;
        Directory.CreateDirectory(dataFolder);
        Settings = new SettingsStore(dataFolder);
        Client = new OllamaClient(_http, () => Settings.Current.Preferences.OllamaUrl);
        Server = new OllamaServer(Client, Settings, Log, options.SearchesForOllama);
        Installer = new OllamaInstaller(_http, dataFolder, Log);
        Catalog = new ModelCatalog(_http, dataFolder);
        Registry = new RegistryClient(_http);
        Models = new ModelService(Client, Server, Registry, Monitor, Settings, Log);
        Downloads = new DownloadManager(Models, Log);
        Providers = new ProviderService(_http, Settings, Log);
        SpeechModels = new SpeechModelStore(_http, dataFolder, Log);
        _reader = new ContentReader(Environment.ProcessPath ?? "", dataFolder, Log);
        Attachments = new AttachmentStore(dataFolder, _reader);
        Backgrounds = new BackgroundStore(dataFolder);
        Knowledge = new KnowledgeBase(dataFolder, options.KnowledgeFolder, Settings, _reader, Log);
        Chats = new ChatStore(dataFolder, Attachments);
        Permissions = new PermissionBroker(Settings, request => Publish("permission.requested", request));
        Engine = new ChatEngine(
            Client,
            Models,
            Providers,
            Chats,
            Attachments,
            new AgentTools(Ides, Settings),
            Knowledge,
            Permissions,
            Settings,
            Publish);

        Log.Added += entry => Publish("log.added", entry);
        Models.Changed += () => Publish("models.changed", new { });
        Knowledge.Changed += () => Publish("knowledge.changed", new { });
        Downloads.Progress += state => Publish("pull.progress", state);
    }

    /// <summary>Events for the UI: name and content.</summary>
    public event Action<string, object>? EventPublished;

    public AppOptions Options { get; }

    public ActivityLog Log { get; } = new();

    public SystemMonitor Monitor { get; } = new();

    public IdeLocator Ides { get; } = new();

    public SettingsStore Settings { get; }

    public OllamaClient Client { get; }

    public OllamaServer Server { get; }

    public OllamaInstaller Installer { get; }

    public ModelCatalog Catalog { get; }

    public RegistryClient Registry { get; }

    public ModelService Models { get; }

    public DownloadManager Downloads { get; }

    public ProviderService Providers { get; }

    public SpeechModelStore SpeechModels { get; }

    public AttachmentStore Attachments { get; }

    public BackgroundStore Backgrounds { get; }

    public KnowledgeBase Knowledge { get; }

    public ChatStore Chats { get; }

    public PermissionBroker Permissions { get; }

    public ChatEngine Engine { get; }

    public void Publish(string name, object content) => EventPublished?.Invoke(name, content);

    public void Dispose()
    {
        if (Settings.Current.Preferences.UnloadOnExit)
        {
            // Without this the model would keep the video memory after the window is closed.
            using var timeout = new CancellationTokenSource(ExitTimeout);
            try
            {
                Task.Run(() => Models.SwitchOffOwnAsync(timeout.Token)).Wait();
            }
            catch (AggregateException)
            {
                // The server is gone, and the model went with it.
            }
        }

        Knowledge.Dispose();
        _reader.Dispose();
        Server.Dispose();
        Monitor.Dispose();
        _http.Dispose();
    }
}
