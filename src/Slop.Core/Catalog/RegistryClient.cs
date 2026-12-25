using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Slop.Core.Common;
using Slop.Core.Fit;

namespace Slop.Core.Catalog;

/// <summary>A model that is not downloaded yet: its exact size and parameters.</summary>
public sealed record RemoteModel(string Name, long DownloadBytes, ModelArchitecture Architecture);

/// <summary>
/// Looks into a model in the registry before downloading it: the size comes from the manifest,
/// the parameters from the first kilobytes of the weights file.
/// </summary>
public sealed partial class RegistryClient(HttpClient http)
{
    private const string OllamaRegistry = "registry.ollama.ai";
    private const string HuggingFace = "hf.co";
    private const int HeaderBytes = 256 * 1024;
    private const string WeightsType = "application/vnd.ollama.image.model";
    private const string ProjectorType = "application/vnd.ollama.image.projector";

    public async Task<RemoteModel> InspectAsync(string name, CancellationToken cancellationToken)
    {
        var reference = ParseReference(name);
        var manifest = await ReadManifestAsync(reference, cancellationToken);
        var layers = manifest.Layers ?? [];
        var total = layers.Sum(layer => layer.Size);
        var weights = layers.FirstOrDefault(layer => layer.MediaType == WeightsType);
        var architecture = weights == null
            ? new ModelArchitecture { WeightsBytes = total }
            : await ReadArchitectureAsync(reference, weights.Digest, total, cancellationToken);
        return new RemoteModel(
            name,
            total,
            architecture with { HasVision = architecture.HasVision || layers.Any(layer => layer.MediaType == ProjectorType) });
    }

    internal static ModelReference ParseReference(string name)
    {
        var match = ReferencePattern().Match(name.Trim());
        if (!match.Success)
        {
            throw new UserException("Имя модели должно быть вида qwen3:8b, автор/модель:тег или hf.co/автор/модель:тег.");
        }

        var host = match.Groups["host"].Success ? HuggingFace : OllamaRegistry;
        var owner = match.Groups["owner"].Success ? match.Groups["owner"].Value : "library";
        var tag = match.Groups["tag"].Success ? match.Groups["tag"].Value : "latest";
        return new ModelReference(host, owner, match.Groups["model"].Value, tag);
    }

    private async Task<Manifest> ReadManifestAsync(ModelReference reference, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(reference.Url($"manifests/{reference.Tag}"), cancellationToken);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                throw new UserException($"Модель «{reference.Model}:{reference.Tag}» не найдена.");
            }

            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return JsonSerializer.Deserialize<Manifest>(json, Json.App) ?? new Manifest();
        }
        catch (HttpRequestException)
        {
            throw new UserException("Нет связи с реестром моделей. Проверьте интернет и повторите.");
        }
    }

    private async Task<ModelArchitecture> ReadArchitectureAsync(
        ModelReference reference,
        string digest,
        long totalBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, reference.Url($"blobs/{digest}"));
            request.Headers.Range = new RangeHeaderValue(0, HeaderBytes - 1);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            var header = new byte[HeaderBytes];
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var length = await stream.ReadAtLeastAsync(header, HeaderBytes, throwOnEndOfStream: false, cancellationToken);
            var metadata = GgufReader.ReadMetadata(new MemoryStream(header, 0, length));
            return ModelArchitecture.FromMetadata(metadata, totalBytes);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or IOException)
        {
            // The size alone still gives a rough answer.
            return new ModelArchitecture { WeightsBytes = totalBytes };
        }
    }

    [GeneratedRegex(@"^(?:(?<host>hf\.co|huggingface\.co)/)?(?:(?<owner>[\w.-]+)/)?(?<model>[\w.-]+)(?::(?<tag>[\w.-]+))?$")]
    private static partial Regex ReferencePattern();

    private sealed record Manifest
    {
        public List<ManifestLayer>? Layers { get; init; }
    }

    private sealed record ManifestLayer
    {
        public string MediaType { get; init; } = "";
        public string Digest { get; init; } = "";
        public long Size { get; init; }
    }
}

internal sealed record ModelReference(string Host, string Owner, string Model, string Tag)
{
    public string Url(string path) => $"https://{Host}/v2/{Owner}/{Model}/{path}";
}
