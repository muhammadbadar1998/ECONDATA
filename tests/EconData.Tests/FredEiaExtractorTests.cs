using System.Net;
using System.Text;
using EconData.Core.Configuration;
using EconData.Core.Extraction;

namespace EconData.Tests;

public class FredEiaExtractorTests
{
    private const string FredJson = """
        {"observations":[
          {"date":"2024-01-02","value":"70.5"},
          {"date":"2024-01-03","value":"."},
          {"date":"2024-01-04","value":71.25},
          {"date":"2024-01-05"},
          {"value":"1.0"},
          {"date":"2024-01-06","value":null}
        ]}
        """;

    private const string EiaJson = """
        {"response":{"data":[
          {"period":"2024-01-05","value":123.4},
          {"period":"2024-01-12","value":"456.7"},
          {"period":"2024-01-19"},
          {"value":1.0},
          {"period":"2024-01-26","value":null}
        ]}}
        """;

    private static MetricsCatalog Catalog() => MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

    [Fact]
    public async Task MissingFredKeySkipsWithoutHttp()
    {
        using var http = new HttpClient(new ThrowingHandler());
        var extractor = new FredExtractor(http, apiKey: string.Empty);

        var series = await extractor.FetchMetricSeriesAsync("brent_crude_price_daily", Catalog());

        Assert.Empty(series);
    }

    [Fact]
    public async Task FredParsesObservationsAndMissingMarker()
    {
        using var http = new HttpClient(new CannedHandler(FredJson));
        var extractor = new FredExtractor(http, apiKey: "key");

        var series = Assert.Single(await extractor.FetchMetricSeriesAsync("brent_crude_price_daily", Catalog()));

        Assert.Equal(new[] { "2024-01-02", "2024-01-03", "2024-01-04", "2024-01-05", null, "2024-01-06" }, series.Periods);
        Assert.Equal("70.5", series.Values[0]);
        Assert.Null(series.Values[1]);
        Assert.Equal("71.25", series.Values[2]);
        Assert.Null(series.Values[3]);
        Assert.Equal("1.0", series.Values[4]);
        Assert.Null(series.Values[5]);
        Assert.Equal("DCOILBRENTEU", series.SeriesName);
    }

    [Fact]
    public async Task FredMalformedPayloadReturnsEmpty()
    {
        using var http = new HttpClient(new CannedHandler("""{"unexpected":true}"""));
        var extractor = new FredExtractor(http, apiKey: "key");

        Assert.Empty(await extractor.FetchMetricSeriesAsync("brent_crude_price_daily", Catalog()));
    }

    [Fact]
    public async Task FredRetriesTransientServerError()
    {
        var handler = new SequenceHandler(HttpStatusCode.InternalServerError, FredJson);
        using var http = new HttpClient(handler);
        var extractor = new FredExtractor(http, apiKey: "key", retryDelay: _ => TimeSpan.Zero);

        var series = await extractor.FetchMetricSeriesAsync("brent_crude_price_daily", Catalog());

        Assert.Single(series);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task FredPersistentServerErrorThrows()
    {
        var handler = new SequenceHandler(
            HttpStatusCode.InternalServerError,
            HttpStatusCode.InternalServerError,
            HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler);
        var extractor = new FredExtractor(http, apiKey: "key", retryDelay: _ => TimeSpan.Zero);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            extractor.FetchMetricSeriesAsync("brent_crude_price_daily", Catalog()));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task MissingEiaKeySkipsWithoutHttp()
    {
        using var http = new HttpClient(new ThrowingHandler());
        var extractor = new EiaExtractor(http, apiKey: string.Empty);

        var series = await extractor.FetchMetricSeriesAsync("us_crude_oil_stocks", Catalog());

        Assert.Empty(series);
    }

    [Fact]
    public async Task EiaParsesDataArray()
    {
        using var http = new HttpClient(new CannedHandler(EiaJson));
        var extractor = new EiaExtractor(http, apiKey: "key");

        var series = Assert.Single(await extractor.FetchMetricSeriesAsync("us_crude_oil_stocks", Catalog()));

        Assert.Equal(new[] { "2024-01-05", "2024-01-12", "2024-01-19", null, "2024-01-26" }, series.Periods);
        Assert.Equal("123.4", series.Values[0]);
        Assert.Equal("456.7", series.Values[1]);
        Assert.Null(series.Values[2]);
        Assert.Equal("1.0", series.Values[3]);
        Assert.Null(series.Values[4]);
        Assert.Equal("PET.WCESTUS1.W", series.SeriesName);
    }

    [Fact]
    public async Task EiaMalformedPayloadReturnsEmpty()
    {
        using var http = new HttpClient(new CannedHandler("""{"unexpected":true}"""));
        var extractor = new EiaExtractor(http, apiKey: "key");

        Assert.Empty(await extractor.FetchMetricSeriesAsync("us_crude_oil_stocks", Catalog()));
    }

    [Fact]
    public async Task UnknownMetricThrowsForKeyedSources()
    {
        using var http = new HttpClient(new CannedHandler(FredJson));
        var fred = new FredExtractor(http, apiKey: "key");
        var eia = new EiaExtractor(http, apiKey: "key");

        await Assert.ThrowsAsync<ArgumentException>(() => fred.FetchMetricSeriesAsync("nope", Catalog()));
        await Assert.ThrowsAsync<ArgumentException>(() => eia.FetchMetricSeriesAsync("nope", Catalog()));
    }

    private sealed class CannedHandler : HttpMessageHandler
    {
        private readonly string _json;

        public CannedHandler(string json) => _json = json;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_json, Encoding.UTF8, "application/json"),
            });
    }

    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly Queue<object> _responses;

        public SequenceHandler(params object[] responses) => _responses = new Queue<object>(responses);

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var next = _responses.Dequeue();
            return Task.FromResult(next is HttpStatusCode status
                ? new HttpResponseMessage(status)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent((string)next, Encoding.UTF8, "application/json"),
                });
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("HTTP must not be called when the key is missing.");
    }
}
