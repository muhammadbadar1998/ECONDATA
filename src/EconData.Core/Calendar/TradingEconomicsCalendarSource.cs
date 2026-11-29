using System.Globalization;
using EconData.Core.Extraction;
using NLog;

namespace EconData.Core.Calendar;

/// <summary>Fetches provider calendar events for a set of country names and a date window.</summary>
public interface ICalendarEventsSource
{
    Task<IReadOnlyList<CalendarRawEvent>> FetchAsync(
        IReadOnlyList<string> countries,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken = default);
}

/// <summary>Fetches the Trading Economics calendar for the mapped countries; a missing key skips.</summary>
public sealed class TradingEconomicsCalendarSource : ICalendarEventsSource
{
    public const string DefaultBaseUrl = "https://api.tradingeconomics.com";

    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly ILogger _logger;
    private readonly HttpJsonFetcher _fetcher;

    public TradingEconomicsCalendarSource(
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

    public async Task<IReadOnlyList<CalendarRawEvent>> FetchAsync(
        IReadOnlyList<string> countries,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(countries);
        if (countries.Count == 0)
        {
            return Array.Empty<CalendarRawEvent>();
        }

        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            _logger.Warn("TRADING_ECONOMICS_API_KEY is not set; skipping calendar sync.");
            return Array.Empty<CalendarRawEvent>();
        }

        var countryPath = string.Join(",", countries.Select(Uri.EscapeDataString));
        var requestUri =
            $"{_baseUrl}/calendar/country/{countryPath}" +
            $"/{from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}/{to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" +
            $"?c={Uri.EscapeDataString(_apiKey)}";
        _logger.Info("Fetching Trading Economics calendar {From}..{To} for {Countries} countries...", from, to, countries.Count);

        using var document = await _fetcher.GetAsync(requestUri, cancellationToken).ConfigureAwait(false);
        return TradingEconomicsParser.Parse(document.RootElement.GetRawText());
    }
}
