using System.Text.Json;
using EconData.Core.Configuration;
using NLog;

namespace EconData.Core.Extraction;

/// <summary>Fetches an EIA v2 series by id; a missing API key skips the metric.</summary>
public sealed class EiaExtractor : ISeriesSource
{
    public const string DefaultBaseUrl = "https://api.eia.gov/v2";

    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly ILogger _logger;
    private readonly HttpJsonFetcher _fetcher;

    public EiaExtractor(
        HttpClient httpClient,
        string apiKey,
        string baseUrl = DefaultBaseUrl,
        int timeoutSeconds = 30,
        ILogger? logger = null,
        Func<int, TimeSpan>? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey ?? string.Empty;
        httpClient.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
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

        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            _logger.Warn("EIA_API_KEY is not set; skipping metric '{Metric}'.", metricCode);
            return Array.Empty<RawSeries>();
        }

        var requestUri =
            $"{_baseUrl}/seriesid/{Uri.EscapeDataString(metric.IndicatorCode)}" +
            $"?api_key={Uri.EscapeDataString(_apiKey)}";
        _logger.Info("Fetching EIA series {Series} for '{Metric}'...", metric.IndicatorCode, metricCode);

        using var document = await _fetcher.GetAsync(requestUri, cancellationToken).ConfigureAwait(false);
        return Parse(document.RootElement, metric.IndicatorCode);
    }

    private static IReadOnlyList<RawSeries> Parse(JsonElement root, string seriesName)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("response", out var response)
            || response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<RawSeries>();
        }

        var periods = new List<string?>();
        var values = new List<string?>();
        foreach (var observation in data.EnumerateArray())
        {
            periods.Add(observation.TryGetProperty("period", out var period) && period.ValueKind == JsonValueKind.String
                ? period.GetString()
                : null);
            values.Add(ReadValue(observation));
        }

        return new[] { new RawSeries(new Dictionary<string, string>(StringComparer.Ordinal), periods, values, seriesName) };
    }

    private static string? ReadValue(JsonElement observation)
    {
        if (!observation.TryGetProperty("value", out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }
}
