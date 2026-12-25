using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Common;
using Slop.Core.Ollama;
using Slop.Core.Settings;

namespace Slop.Core.Providers;

/// <summary>Free clouds and programs similar to Ollama: connects them and talks to their models.</summary>
public sealed class ProviderService(HttpClient http, SettingsStore settings, ActivityLog log)
{
    /// <summary>Models of clouds change rarely, so the list is not asked for again every time.</summary>
    private static readonly TimeSpan ListLifetime = TimeSpan.FromMinutes(30);

    private readonly OpenAiClient _client = new(http);
    private readonly ConcurrentDictionary<string, CachedList> _lists = new();

    /// <summary>Connected services with their models. A service that does not answer is returned with an error.</summary>
    public async Task<IReadOnlyList<ProviderCard>> ListAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (refresh)
        {
            _lists.Clear();
        }

        return await Task.WhenAll(settings.Current.Providers.Select(provider => CreateCardAsync(provider, cancellationToken)));
    }

    /// <summary>Checks the address and the key by asking for the models, then saves them.</summary>
    public async Task ConnectAsync(string id, string name, string baseUrl, string key, CancellationToken cancellationToken)
    {
        var preset = ProviderCatalog.Find(id);
        var provider = new ProviderSettings
        {
            Id = preset?.Id ?? "custom-" + Guid.NewGuid().ToString("N")[..8],
            Name = preset?.Name ?? name.Trim(),
            BaseUrl = (preset?.BaseUrl ?? baseUrl).Trim().TrimEnd('/'),
            ProtectedKey = KeyProtector.Protect(key.Trim()),
        };
        var uri = ParseAddress(provider.BaseUrl);
        if (provider.Name.Length == 0)
        {
            provider = provider with { Name = uri.Authority };
        }

        if (preset != null && !preset.IsLocal && key.Trim().Length == 0)
        {
            throw new UserException($"Нужен ключ {preset.Name}.");
        }

        if (provider.Id == ProviderCatalog.OpenRouter)
        {
            // This service shows its models to everyone, so the key needs a check of its own.
            await _client.GetAsync(EndpointOf(provider), provider.BaseUrl + "/key", cancellationToken);
        }
        else if (preset != null && preset.KeyCheckModel.Length > 0)
        {
            await _client.CheckKeyAsync(EndpointOf(provider), preset.KeyCheckModel, cancellationToken);
        }

        var models = await ReadModelsAsync(provider, cancellationToken);
        if (models.Count == 0)
        {
            throw new UserException($"{provider.Name}: сервис ответил, но моделей для чата в нём нет.");
        }

        _lists[provider.Id] = new CachedList(DateTimeOffset.Now, models);
        settings.SaveProvider(provider);
        log.Add(ActivityLog.Info, $"Подключён сервис {provider.Name}, моделей: {models.Count}");
    }

    public void Disconnect(string id)
    {
        settings.RemoveProvider(id);
        _lists.TryRemove(id, out _);

        var preferences = settings.Current.Preferences;
        if (preferences.AdvisorModel.Length > 0 && ProviderModelName.Parse(preferences.AdvisorModel).ProviderId == id)
        {
            settings.SavePreferences(preferences with { AdvisorModel = "" });
        }
    }

    /// <summary>Programs similar to Ollama: which of them are installed and which already accept connections.</summary>
    public async Task<IReadOnlyList<LocalProgram>> FindLocalAsync(CancellationToken cancellationToken)
    {
        var connected = settings.Current.Providers.Select(provider => provider.Id).ToHashSet();
        var presets = ProviderCatalog.Presets.Where(preset => preset.IsLocal && !connected.Contains(preset.Id));
        return await Task.WhenAll(presets.Select(preset => CheckAsync(preset, cancellationToken)));
    }

    /// <summary>The service a model belongs to, without the list of its models.</summary>
    internal ProviderCard ServiceOf(string name) => DescribeProvider(FindProvider(ProviderModelName.Parse(name).ProviderId));

    internal async Task<ProviderModel> GetModelAsync(string name, CancellationToken cancellationToken)
    {
        var (providerId, modelId) = ProviderModelName.Parse(name);
        var models = await GetModelsAsync(FindProvider(providerId), cancellationToken);
        return models.FirstOrDefault(model => model.Id == modelId)
            ?? throw new UserException($"Модели «{modelId}» больше нет в сервисе. Выберите другую.");
    }

    internal IAsyncEnumerable<ChatChunk> ChatAsync(string name, JsonObject request, CancellationToken cancellationToken)
    {
        var (providerId, modelId) = ProviderModelName.Parse(name);
        return _client.ChatAsync(EndpointOf(FindProvider(providerId)), OpenAiRequest.From(request, modelId), cancellationToken);
    }

    private static ProviderCard DescribeProvider(ProviderSettings provider) => new()
    {
        Id = provider.Id,
        Name = provider.Name,
        BaseUrl = provider.BaseUrl,
        IsLocal = ParseAddress(provider.BaseUrl).IsLoopback,
    };

    private async Task<ProviderCard> CreateCardAsync(ProviderSettings provider, CancellationToken cancellationToken)
    {
        var card = DescribeProvider(provider);
        try
        {
            var models = await GetModelsAsync(provider, cancellationToken);
            return card with { Models = models.Select(model => model with { Profile = settings.ProfileFor(model.Name) }).ToArray() };
        }
        catch (UserException exception)
        {
            return card with { Error = exception.Message };
        }
    }

    private async Task<LocalProgram> CheckAsync(ProviderPreset preset, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.GetAsync(new ProviderEndpoint(preset.Name, preset.BaseUrl, ""), preset.BaseUrl + "/models", cancellationToken);
            if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("data", out _))
            {
                return new LocalProgram(preset, LocalProgramStatus.Running);
            }
        }
        catch (UserException)
        {
            // Nobody answers at this address.
        }

        var isInstalled = LocalProgramFinder.IsInstalled(preset.ProgramName);
        return new LocalProgram(preset, isInstalled ? LocalProgramStatus.Installed : LocalProgramStatus.NotFound);
    }

    private async Task<IReadOnlyList<ProviderModel>> GetModelsAsync(ProviderSettings provider, CancellationToken cancellationToken)
    {
        if (_lists.TryGetValue(provider.Id, out var known) && DateTimeOffset.Now - known.ReadAt < ListLifetime)
        {
            return known.Models;
        }

        var models = await ReadModelsAsync(provider, cancellationToken);
        _lists[provider.Id] = new CachedList(DateTimeOffset.Now, models);
        return models;
    }

    private async Task<IReadOnlyList<ProviderModel>> ReadModelsAsync(ProviderSettings provider, CancellationToken cancellationToken) =>
        ProviderModelReader.Read(
            provider.Id,
            await _client.GetAsync(EndpointOf(provider), provider.BaseUrl + "/models", cancellationToken));

    private ProviderSettings FindProvider(string id) =>
        settings.Current.Providers.FirstOrDefault(provider => provider.Id == id)
        ?? throw new UserException("Сервис этой модели отключён. Выберите другую модель или подключите его снова.");

    private static ProviderEndpoint EndpointOf(ProviderSettings provider)
    {
        var key = KeyProtector.Unprotect(provider.ProtectedKey);
        return provider.ProtectedKey.Length > 0 && key.Length == 0
            ? throw new UserException($"{provider.Name}: сохранённый ключ не читается на этом компьютере. Введите его заново.")
            : new ProviderEndpoint(provider.Name, provider.BaseUrl, key);
    }

    private static Uri ParseAddress(string address)
    {
        var isValid = Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

        // Without encryption the key and the messages could be read on the way.
        return isValid && uri != null
            ? uri
            : throw new UserException("Адрес должен начинаться с https://, а для программы на этом компьютере с http://127.0.0.1");
    }

    private sealed record CachedList(DateTimeOffset ReadAt, IReadOnlyList<ProviderModel> Models);
}
