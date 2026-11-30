using System.Globalization;
using System.Text.Json;
using EconData.Core.Configuration;
using NLog;

namespace EconData.Core.Extraction;

/// <summary>Fetches economic series from the DBnomics REST API with retries and paging.</summary>
public sealed class DBnomicsExtractor : ISeriesSource
{
    public const string DefaultBaseUrl = "https://api.db.nomics.world/v22";

    private readonly string _baseUrl;
    private readonly ILogger _logger;
    private readonly HttpJsonFetcher _fetcher;

    public DBnomicsExtractor(
        HttpClient httpClient,
        string baseUrl = DefaultBaseUrl,
        int timeoutSeconds = 30,
        ILogger? logger = null,
        Func<int, TimeSpan>? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        _baseUrl = baseUrl.TrimEnd('/');
        httpClient.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        if (httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("EconDataPipeline/1.0 (Economic Data Extraction Infra)");
        }

        _logger = logger ?? LogManager.CreateNullLogger();
        _fetcher = new HttpJsonFetcher(httpClient, _logger, retryDelay);
    }

    public async Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
        string metricCode,
        MetricsCatalog catalog,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var metric = catalog.Get(metricCode)
            ?? throw new ArgumentException($"Unknown metric code: '{metricCode}'.", nameof(metricCode));

        var url = $"{_baseUrl}/series/{metric.Provider}/{metric.Dataset}";
        var dimensionsFilter = BuildDimensionsFilter(metric);

        _logger.Info(
            "Fetching series for '{Metric}' (Indicator: {Indicator}) from {Provider}/{Dataset}...",
            metricCode,
            metric.IndicatorCode,
            metric.Provider,
            metric.Dataset);
        _logger.Debug("GET {Url} dimensions={Dimensions} limit={Limit}", url, dimensionsFilter, limit);

        var all = new List<RawSeries>();
        var offset = 0;
        while (true)
        {
            var query =
                $"dimensions={Uri.EscapeDataString(dimensionsFilter)}&observations=1" +
                $"&limit={limit.ToString(CultureInfo.InvariantCulture)}&offset={offset.ToString(CultureInfo.InvariantCulture)}";
            var requestUri = $"{url}?{query}";

            using var document = await _fetcher.GetAsync(requestUri, cancellationToken).ConfigureAwait(false);
            var page = ParsePage(document.RootElement, out var numFound);
            all.AddRange(page);

            _logger.Info("Retrieved {Retrieved}/{Found} series for {Metric}...", all.Count, numFound, metricCode);
            var lastPage = numFound > 0
                ? all.Count >= numFound
                : page.Count < limit;
            if (page.Count == 0 || lastPage)
            {
                break;
            }

            offset += page.Count;
        }

        _logger.Debug("Finished fetch for '{Metric}': {Count} series.", metricCode, all.Count);
        return all;
    }

    private static List<RawSeries> ParsePage(JsonElement root, out int numFound)
    {
        numFound = 0;
        var page = new List<RawSeries>();

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("series", out var seriesNode)
            || seriesNode.ValueKind != JsonValueKind.Object)
        {
            return page;
        }

        if (seriesNode.TryGetProperty("num_found", out var found) && found.ValueKind == JsonValueKind.Number)
        {
            numFound = found.GetInt32();
        }

        if (seriesNode.TryGetProperty("docs", out var docs) && docs.ValueKind == JsonValueKind.Array)
        {
            foreach (var doc in docs.EnumerateArray())
            {
                page.Add(ParseSeries(doc));
            }
        }

        return page;
    }

    private static RawSeries ParseSeries(JsonElement doc)
    {
        var dimensions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (doc.TryGetProperty("dimensions", out var dims) && dims.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in dims.EnumerateObject())
            {
                dimensions[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? string.Empty
                    : property.Value.ToString();
            }
        }

        var seriesName = doc.TryGetProperty("series_name", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString()
            : null;

        return new RawSeries(dimensions, ReadScalarArray(doc, "period"), ReadScalarArray(doc, "value"), seriesName);
    }

    private static List<string?> ReadScalarArray(JsonElement doc, string property)
    {
        var values = new List<string?>();
        if (doc.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                values.Add(item.ValueKind switch
                {
                    JsonValueKind.String => item.GetString(),
                    JsonValueKind.Number => item.GetRawText(),
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    _ => item.ToString(),
                });
            }
        }

        return values;
    }

    private static string BuildDimensionsFilter(MetricDefinition metric)
    {
        if (metric.DimensionFilters.Count > 0)
        {
            return JsonSerializer.Serialize(metric.DimensionFilters);
        }

        var provider = metric.Provider;
        var key = provider == "IMF" && metric.Dataset == "WEO"
            ? "weo-subject-code"
            : provider == "OECD"
                ? "INDICATOR"
                : "indicator";
        return JsonSerializer.Serialize(new Dictionary<string, string[]> { [key] = new[] { metric.IndicatorCode } });
    }
}
