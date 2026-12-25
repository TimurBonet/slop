using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Slop.Core.Common;

namespace Slop.Core.Catalog;

public sealed record CatalogModel
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<string> Sizes { get; init; } = [];
    public string Pulls { get; init; } = "";
    public string Updated { get; init; } = "";
}

public sealed record CatalogTag(string Name, long SizeBytes, string Context, string Input);

/// <summary>Reads the model list from ollama.com, because Ollama has no API for searching models.</summary>
public sealed partial class ModelCatalog(HttpClient http, string dataFolder)
{
    private const string LibraryUrl = "https://ollama.com/library?sort=popular";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);
    private static readonly HashSet<string> KnownCapabilities = ["vision", "tools", "thinking", "embedding", "audio", "cloud"];

    private readonly string _cachePath = Path.Combine(dataFolder, "catalog.json");

    public async Task<IReadOnlyList<CatalogModel>> ListAsync(bool refresh, CancellationToken cancellationToken)
    {
        var isFresh = File.Exists(_cachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(_cachePath) < CacheLifetime;
        if (isFresh && !refresh)
        {
            return ReadCache();
        }

        var models = ParseLibrary(await DownloadAsync(LibraryUrl, cancellationToken));
        if (models.Count == 0)
        {
            throw new UserException("Не удалось разобрать каталог ollama.com. Модель можно скачать, введя её имя.");
        }

        AtomicFile.WriteAllText(_cachePath, JsonSerializer.Serialize(models, Json.App));
        return models;
    }

    public async Task<IReadOnlyList<CatalogTag>> ListTagsAsync(string model, CancellationToken cancellationToken)
    {
        if (!ModelNamePattern().IsMatch(model))
        {
            throw new UserException("Недопустимое имя модели.");
        }

        return ParseTags(await DownloadAsync($"https://ollama.com/library/{model}/tags", cancellationToken));
    }

    internal static IReadOnlyList<CatalogModel> ParseLibrary(string html)
    {
        var models = new List<CatalogModel>();
        foreach (var card in html.Split("<li").Skip(1))
        {
            var link = LibraryLinkPattern().Match(card);
            if (!link.Success)
            {
                continue;
            }

            var labels = SpanPattern().Matches(card).Select(match => Decode(match.Groups[1].Value)).ToArray();
            var sizes = labels.Where(label => SizePattern().IsMatch(label)).ToArray();
            var capabilities = labels.Where(KnownCapabilities.Contains).ToArray();
            var isCloudOnly = capabilities.Contains("cloud") && sizes.Length == 0;
            if (isCloudOnly)
            {
                continue;
            }

            var pulls = PullsPattern().Match(card);
            var updated = UpdatedPattern().Match(card);
            models.Add(new CatalogModel
            {
                Name = link.Groups[1].Value,
                Description = Decode(ParagraphPattern().Match(card).Groups[1].Value),
                Capabilities = capabilities.Where(capability => capability != "cloud").ToArray(),
                Sizes = sizes,
                Pulls = pulls.Success ? pulls.Groups[1].Value : "",
                Updated = updated.Success ? updated.Groups[1].Value : "",
            });
        }

        return models.DistinctBy(model => model.Name).ToArray();
    }

    internal static IReadOnlyList<CatalogTag> ParseTags(string html)
    {
        var tags = new List<CatalogTag>();
        foreach (Match row in TagRowPattern().Matches(html))
        {
            var text = Decode(MarkupPattern().Replace(row.Groups[2].Value, " "));
            var size = TagSizePattern().Match(text);
            if (!size.Success)
            {
                // Cloud variants have no size: there is nothing to download.
                continue;
            }

            var context = TagContextPattern().Match(text);
            var input = TagInputPattern().Match(text);
            tags.Add(new CatalogTag(
                row.Groups[1].Value,
                ParseSize(size),
                context.Success ? context.Groups[1].Value : "",
                input.Success ? input.Groups[1].Value : ""));
        }

        return tags.DistinctBy(tag => tag.Name).ToArray();
    }

    private static long ParseSize(Match match)
    {
        var number = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var unit = match.Groups[2].Value switch
        {
            "TB" => 1e12,
            "GB" => 1e9,
            "MB" => 1e6,
            _ => 1e3,
        };
        return (long)(number * unit);
    }

    private static string Decode(string html) =>
        SpacePattern().Replace(WebUtility.HtmlDecode(html), " ").Trim();

    private async Task<string> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            return await http.GetStringAsync(url, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new UserException("Нет связи с ollama.com. Проверьте интернет и повторите.");
        }
    }

    private IReadOnlyList<CatalogModel> ReadCache()
    {
        try
        {
            return JsonSerializer.Deserialize<List<CatalogModel>>(File.ReadAllText(_cachePath), Json.App) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9._-]*$")]
    private static partial Regex ModelNamePattern();

    [GeneratedRegex("href=\"/library/([^\"/:]+)\"")]
    private static partial Regex LibraryLinkPattern();

    [GeneratedRegex(@"<span[^>]*>([^<]*)</span>")]
    private static partial Regex SpanPattern();

    [GeneratedRegex(@"<p[^>]*>([^<]*)</p>")]
    private static partial Regex ParagraphPattern();

    [GeneratedRegex(@"^(e?\d+(\.\d+)?|\d+x\d+(\.\d+)?)[mbt]$")]
    private static partial Regex SizePattern();

    [GeneratedRegex(@"<span[^>]*>([\d.]+[KMB]?)</span>\s*<span[^>]*>(?:&nbsp;|\s)*Pulls")]
    private static partial Regex PullsPattern();

    [GeneratedRegex("title=\"([A-Z][a-z]{2} \\d{1,2}, \\d{4})")]
    private static partial Regex UpdatedPattern();

    [GeneratedRegex("<a href=\"/library/([^\"]+:[^\"]+)\" class=\"md:hidden[^\"]*\">(.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex TagRowPattern();

    [GeneratedRegex(@"\b(\d+(?:\.\d+)?)\s?(TB|GB|MB|KB)\b")]
    private static partial Regex TagSizePattern();

    [GeneratedRegex(@"([\d.]+[KM]) context")]
    private static partial Regex TagContextPattern();

    [GeneratedRegex(@"([A-Z][A-Za-z, ]*?) input")]
    private static partial Regex TagInputPattern();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex MarkupPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacePattern();
}
