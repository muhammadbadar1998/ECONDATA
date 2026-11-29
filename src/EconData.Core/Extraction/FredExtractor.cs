using System.Text.Json;
using EconData.Core.Configuration;
using NLog;

namespace EconData.Core.Extraction;

/// <summary>Fetches a daily FRED series by id; a missing API key skips the metric.</summary>
public sealed class FredExtractor : ISeriesSource
{
    public const string DefaultBaseUrl = "https://api.stlouisfed.org/fred";

    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly ILogger _logger;
    private readonly HttpJsonFetcher _fetcher;

    public FredExtractor(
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
        SetTimeout(httpClient, timeoutSeconds);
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
            _logger.Warn("FRED_API_KEY is not set; skipping metric '{Metric}'.", metricCode);
            return Array.Empty<RawSeries>();
        }

        var requestUri =
            $"{_baseUrl}/series/observations?series_id={Uri.EscapeDataString(metric.IndicatorCode)}" +
            $"&api_key={Uri.EscapeDataString(_apiKey)}&file_type=json";
        _logger.Info("Fetching FRED series {Series} for '{Metric}'...", metric.IndicatorCode, metricCode);

        using var document = await _fetcher.GetAsync(requestUri, cancellationToken).ConfigureAwait(false);
        return Parse(document.RootElement, metric.IndicatorCode);
    }

    private static IReadOnlyList<RawSeries> Parse(JsonElement root, string seriesName)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("observations", out var observations)
            || observations.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<RawSeries>();
        }

        var periods = new List<string?>();
        var values = new List<string?>();
        foreach (var observation in observations.EnumerateArray())
        {
            periods.Add(observation.TryGetProperty("date", out var date) && date.ValueKind == JsonValueKind.String
                ? date.GetString()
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

        var token = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        return token == "." ? null : token;
    }

    private static void SetTimeout(HttpClient httpClient, int timeoutSeconds)
        => httpClient.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
}
