using System.Text.Json;
using Slop.Core.Common;
using Slop.Core.Fit;

namespace Slop.Core.Settings;

public sealed class SettingsStore
{
    private readonly Lock _lock = new();
    private readonly string _path;
    private AppSettings _current;

    public SettingsStore(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        _path = Path.Combine(dataFolder, "settings.json");
        _current = Load(_path);
    }

    public AppSettings Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public void SavePreferences(Preferences preferences)
    {
        ValidateUrl(preferences.OllamaUrl);
        Save(settings => settings with { Preferences = preferences });
    }

    public void SaveProfile(string model, ModelProfile profile) =>
        Save(settings => settings with { ModelProfiles = With(settings.ModelProfiles, model, profile) });

    public void SaveMeasurement(string model, MemoryMeasurement measurement) =>
        Save(settings => settings with { Measurements = With(settings.Measurements, model, measurement) });

    public void SaveLastModel(string model) =>
        Save(settings => settings with { LastModel = model });

    /// <summary>Connecting the same service again replaces its key.</summary>
    public void SaveProvider(ProviderSettings provider) =>
        Save(settings => settings with { Providers = [.. settings.Providers.Where(item => item.Id != provider.Id), provider] });

    public void RemoveProvider(string id) =>
        Save(settings => settings with { Providers = settings.Providers.Where(item => item.Id != id).ToList() });

    public ModelProfile ProfileFor(string model) =>
        Current.ModelProfiles.GetValueOrDefault(model, new ModelProfile());

    /// <summary>
    /// Memory analysis describes this computer, so only a server on this computer is accepted.
    /// </summary>
    private static void ValidateUrl(string url)
    {
        var isValid = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttp
            && uri.IsLoopback;
        if (!isValid)
        {
            throw new UserException("Адрес Ollama должен указывать на этот компьютер, например http://127.0.0.1:11434");
        }
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        lock (_lock)
        {
            var updated = change(_current);
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(updated, Json.App));
            _current = updated;
        }
    }

    private static AppSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json.App) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // Keep the damaged file for the user and start with defaults.
            File.Copy(path, path + ".damaged", overwrite: true);
            return new AppSettings();
        }
    }

    private static Dictionary<string, T> With<T>(Dictionary<string, T> source, string key, T value) =>
        new(source) { [key] = value };
}
