using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slop.Core.Common;
using Slop.Core.Ollama;

namespace Slop.Core.Providers;

internal sealed record ProviderEndpoint(string Name, string BaseUrl, string Key);

/// <summary>HTTP client for services with the OpenAI protocol.</summary>
internal sealed class OpenAiClient(HttpClient http)
{
    private const int MaxAttempts = 3;
    private const int MaxErrorLength = 300;
    private const string ChatPath = "/chat/completions";
    private const string DataPrefix = "data:";
    private const string EndOfStream = "[DONE]";
    private static readonly TimeSpan UsualPause = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(20);

    public async Task<JsonElement> GetAsync(ProviderEndpoint endpoint, string address, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReadTimeout);
        try
        {
            using var response = await SendAsync(endpoint, () => new HttpRequestMessage(HttpMethod.Get, address), timeout.Token);
            return await JsonSerializer.DeserializeAsync<JsonElement>(
                await response.Content.ReadAsStreamAsync(timeout.Token),
                Json.App,
                timeout.Token);
        }
        catch (JsonException)
        {
            throw new UserException($"{endpoint.Name}: по этому адресу нет сервера моделей.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UserException($"{endpoint.Name} не отвечает.");
        }
    }

    /// <summary>Services look at the key before the content, so an unfinished request checks it and spends nothing.</summary>
    public async Task CheckKeyAsync(ProviderEndpoint endpoint, string modelId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.BaseUrl + ChatPath)
        {
            Content = new StringContent(new JsonObject { ["model"] = modelId }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var response = await SendOnceAsync(endpoint, request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw await FailureAsync(endpoint, response, cancellationToken);
        }
    }

    public async IAsyncEnumerable<ChatChunk> ChatAsync(
        ProviderEndpoint endpoint,
        JsonObject body,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = body.ToJsonString(Json.App);
        using var response = await SendAsync(
            endpoint,
            () => new HttpRequestMessage(HttpMethod.Post, endpoint.BaseUrl + ChatPath)
            {
                Content = new StringContent(text, Encoding.UTF8, "application/json"),
            },
            cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var answer = new OpenAiStream();
        var line = await reader.ReadLineAsync(cancellationToken);
        while (line != null)
        {
            // Other lines are comments that keep the connection alive.
            var data = line.StartsWith(DataPrefix, StringComparison.Ordinal) ? line[DataPrefix.Length..].Trim() : "";
            if (data == EndOfStream)
            {
                break;
            }

            if (data.Length > 0)
            {
                var item = JsonElement.Parse(data);
                if (item.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                {
                    throw new UserException($"{endpoint.Name}: {ReadError(data)}");
                }

                yield return answer.Next(item);
            }

            line = await reader.ReadLineAsync(cancellationToken);
        }

        yield return answer.Finish();
    }

    /// <summary>Free services often ask to wait a little; a short wait is better than a broken answer.</summary>
    private async Task<HttpResponseMessage> SendAsync(
        ProviderEndpoint endpoint,
        Func<HttpRequestMessage> createRequest,
        CancellationToken cancellationToken)
    {
        var attempt = 1;
        while (true)
        {
            using var request = createRequest();
            var response = await SendOnceAsync(endpoint, request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                var pause = response.Headers.RetryAfter?.Delta ?? UsualPause;
                if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == MaxAttempts || pause > LongestPause)
                {
                    throw await FailureAsync(endpoint, response, cancellationToken);
                }

                await Task.Delay(pause, cancellationToken);
                attempt++;
            }
        }
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        ProviderEndpoint endpoint,
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (endpoint.Key.Length > 0)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.Key);
        }

        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new UserException($"{endpoint.Name} не отвечает. Проверьте, что сервис доступен.");
        }
    }

    private static async Task<UserException> FailureAsync(
        ProviderEndpoint endpoint,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var details = ReadError(await response.Content.ReadAsStringAsync(cancellationToken));
        return new UserException(Explain(endpoint.Name, response.StatusCode, details));
    }

    private static string Explain(string name, HttpStatusCode status, string details)
    {
        var reason = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "ключ не подошёл",
            HttpStatusCode.PaymentRequired => "сервис просит оплату, эта модель не бесплатная",
            HttpStatusCode.TooManyRequests => "бесплатный лимит исчерпан, попробуйте позже или выберите другую модель",
            HttpStatusCode.NotFound => "такого адреса или модели в сервисе нет",
            HttpStatusCode.RequestEntityTooLarge => "сообщение с файлами слишком большое для этой модели",
            HttpStatusCode.BadRequest when details.Contains("API key", StringComparison.OrdinalIgnoreCase) => "ключ не подошёл",
            _ when (int)status >= 500 => "сервис временно не работает",
            _ => "запрос не принят",
        };
        return details.Length > 0 ? $"{name}: {reason}. Ответ сервиса: {details}" : $"{name}: {reason}.";
    }

    /// <summary>The text is usually in error.message, but sometimes in a list, right in "error" or in "detail".</summary>
    private static string ReadError(string text)
    {
        try
        {
            var root = JsonElement.Parse(text);
            var body = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 ? root[0] : root;
            var error = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var inner) ? inner : body;
            var hasText = error.ValueKind == JsonValueKind.Object;
            var message = hasText && (error.TryGetProperty("message", out var value) || error.TryGetProperty("detail", out value)) ? value : error;
            text = message.ValueKind == JsonValueKind.String ? message.GetString() ?? "" : message.GetRawText();
        }
        catch (JsonException)
        {
            // Not JSON, for example an error page: there is nothing useful to show.
            return "";
        }

        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length > MaxErrorLength ? text[..MaxErrorLength] + "…" : text;
    }
}
