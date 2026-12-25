using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Common;

namespace Slop.Core.Ollama;

/// <summary>Thin wrapper over the Ollama HTTP API.</summary>
public sealed class OllamaClient(HttpClient http, Func<string> baseUrl)
{
    private const int KeepLoaded = -1;
    private const int UnloadNow = 0;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Returns an empty string when the server does not answer.</summary>
    public async Task<string> TryGetVersionAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            var response = await http.GetFromJsonAsync<JsonElement>(Url("/api/version"), timeout.Token);
            return response.GetProperty("version").GetString() ?? "";
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or KeyNotFoundException)
        {
            return "";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "";
        }
    }

    public async Task<IReadOnlyList<InstalledModel>> ListModelsAsync(CancellationToken cancellationToken)
    {
        var response = await GetAsync<ModelList<InstalledModel>>("/api/tags", cancellationToken);
        return response.Models ?? [];
    }

    public async Task<IReadOnlyList<RunningModel>> ListRunningAsync(CancellationToken cancellationToken)
    {
        var response = await GetAsync<ModelList<RunningModel>>("/api/ps", cancellationToken);
        return response.Models ?? [];
    }

    public async Task<ShowResponse> ShowAsync(string model, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/show", new JsonObject { ["model"] = model }, cancellationToken);
        return await ReadAsync<ShowResponse>(response, cancellationToken);
    }

    /// <summary>Same as "ollama run": puts the model into memory and keeps it there.</summary>
    public async Task LoadAsync(string model, JsonObject options, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["keep_alive"] = KeepLoaded,
            ["stream"] = false,
            ["options"] = options.DeepClone(),
        };
        using var response = await SendAsync(HttpMethod.Post, "/api/generate", body, cancellationToken);
    }

    /// <summary>Same as "ollama stop".</summary>
    public async Task UnloadAsync(string model, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["model"] = model, ["keep_alive"] = UnloadNow, ["stream"] = false };
        using var response = await SendAsync(HttpMethod.Post, "/api/generate", body, cancellationToken);
    }

    public async Task DeleteAsync(string model, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, "/api/delete", new JsonObject { ["model"] = model }, cancellationToken);
    }

    public IAsyncEnumerable<PullLine> PullAsync(string model, CancellationToken cancellationToken) =>
        StreamAsync<PullLine>("/api/pull", new JsonObject { ["model"] = model, ["stream"] = true }, line => line.Error, cancellationToken);

    public IAsyncEnumerable<ChatChunk> ChatAsync(JsonObject request, CancellationToken cancellationToken)
    {
        request["stream"] = true;
        request["keep_alive"] = KeepLoaded;
        return StreamAsync<ChatChunk>("/api/chat", request, chunk => chunk.Error, cancellationToken);
    }

    private async IAsyncEnumerable<T> StreamAsync<T>(
        string path,
        JsonObject body,
        Func<T, string> errorOf,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, path, body, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var line = await reader.ReadLineAsync(cancellationToken);
        while (line != null)
        {
            if (line.Length > 0)
            {
                var item = Deserialize<T>(line);
                var error = errorOf(item);
                if (error.Length > 0)
                {
                    throw new UserException("Ollama: " + error);
                }

                yield return item;
            }

            line = await reader.ReadLineAsync(cancellationToken);
        }
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        JsonObject? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, Url(path));
        if (body != null)
        {
            request.Content = new StringContent(body.ToJsonString(Json.Ollama), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new UserException("Сервер Ollama не отвечает. Включите его на странице «Система».");
        }

        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            response.Dispose();
            throw new UserException("Ollama: " + ExtractError(text));
        }

        return response;
    }

    private static string ExtractError(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.GetProperty("error").GetString() ?? text;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return text;
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        Deserialize<T>(await response.Content.ReadAsStringAsync(cancellationToken));

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Json.Ollama)
        ?? throw new UserException("Ollama вернула пустой ответ.");

    private string Url(string path) => baseUrl().TrimEnd('/') + path;

    private sealed record ModelList<T>
    {
        public List<T>? Models { get; init; }
    }
}
