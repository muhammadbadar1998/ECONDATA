using System.Net;
using System.Text;
using System.Text.Json;
using EconData.Core.Configuration;
using EconData.Core.Extraction;

namespace EconData.Tests;

public class DBnomicsExtractorTests
{
    private const string CannedJson = """
        {
          "series": {
            "num_found": 2,
            "docs": [
              {"dimensions": {"country": "USA"}, "period": ["2023", "2024"], "value": [1.0, 2.0], "series_name": "US"},
              {"dimensions": {"country": "DEU"}, "period": ["2023"], "value": [3.0], "series_name": "DE"}
            ]
          }
        }
        """;

    [Fact]
    public async Task ParsesSeriesDocsFromASinglePage()
    {
        var handler = new StubHandler(CannedJson);
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var series = await extractor.FetchMetricSeriesAsync("gdp_usd", catalog);

        Assert.Equal(1, handler.Calls);
        Assert.Equal(2, series.Count);
        Assert.Equal("USA", series[0].Dimensions["country"]);
        Assert.Equal(new[] { "2023", "2024" }, series[0].Periods);
        Assert.Equal(1.0, double.Parse(series[0].Values[0]!));
        Assert.Equal("DE", series[1].SeriesName);
    }

    [Theory]
    [InlineData("commodity_price_usd", "FREQ", "M", "UNIT_MEASURE", "USD")]
    [InlineData("eu_oil_stocks_total", "stk_flow", "STKCL_NAT", "siec", "O4000")]
    public async Task UsesCatalogDimensionFiltersForCommoditiesAndInventories(
        string metricCode,
        string firstKey,
        string firstValue,
        string secondKey,
        string secondValue)
    {
        var handler = new StubHandler(CannedJson);
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        await extractor.FetchMetricSeriesAsync(metricCode, catalog);

        var dimensions = RequestDimensions(handler.LastRequestUri!);
        Assert.Contains(firstValue, dimensions[firstKey]);
        Assert.Contains(secondValue, dimensions[secondKey]);
    }

    [Fact]
    public async Task LegacyMetricsKeepIndicatorDimension()
    {
        var handler = new StubHandler(CannedJson);
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        await extractor.FetchMetricSeriesAsync("gdp_usd", catalog);

        var dimensions = RequestDimensions(handler.LastRequestUri!);
        Assert.Equal(new[] { "NY.GDP.MKTP.CD" }, dimensions["indicator"]);
    }

    private static Dictionary<string, string[]> RequestDimensions(Uri uri)
    {
        var segment = uri.Query.TrimStart('?')
            .Split('&')
            .Single(part => part.StartsWith("dimensions=", StringComparison.Ordinal));
        var json = Uri.UnescapeDataString(segment["dimensions=".Length..]);
        return JsonSerializer.Deserialize<Dictionary<string, string[]>>(json)!;
    }

    [Fact]
    public async Task UnknownMetricThrows()
    {
        using var http = new HttpClient(new StubHandler(CannedJson));
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        await Assert.ThrowsAsync<ArgumentException>(() => extractor.FetchMetricSeriesAsync("nope", catalog));
    }

    [Fact]
    public async Task MissingNumFound_AdvancesByPageLengthUntilShortPage()
    {
        var handler = new SequenceHandler(
            Page(2, numFound: null),
            Page(1, numFound: null));
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var series = await extractor.FetchMetricSeriesAsync("gdp_usd", catalog, limit: 2);

        Assert.Equal(2, handler.Calls);
        Assert.Equal(3, series.Count);
    }

    [Fact]
    public async Task MissingNumFound_StopsWhenPageIsShorterThanLimit()
    {
        var handler = new SequenceHandler(Page(1, numFound: null));
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var series = await extractor.FetchMetricSeriesAsync("gdp_usd", catalog, limit: 5);

        Assert.Equal(1, handler.Calls);
        Assert.Single(series);
    }

    [Fact]
    public async Task NumFound_StopsAtReportedTotal()
    {
        var handler = new SequenceHandler(
            Page(2, numFound: 3),
            Page(1, numFound: 3));
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var series = await extractor.FetchMetricSeriesAsync("gdp_usd", catalog, limit: 2);

        Assert.Equal(2, handler.Calls);
        Assert.Equal(3, series.Count);
    }

    [Fact]
    public async Task MalformedPayload_ReturnsEmptyWithoutRetrying()
    {
        var handler = new SequenceHandler("""{"unexpected": true}""");
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var series = await extractor.FetchMetricSeriesAsync("gdp_usd", catalog);

        Assert.Empty(series);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task PermanentClientError_IsNotRetried()
    {
        var handler = new SequenceHandler(HttpStatusCode.BadRequest);
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http, retryDelay: _ => TimeSpan.Zero);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var error = await Assert.ThrowsAsync<HttpStatusException>(() => extractor.FetchMetricSeriesAsync("gdp_usd", catalog));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task TransientServerError_RetriesAndSucceeds()
    {
        var handler = new SequenceHandler(HttpStatusCode.InternalServerError, Page(1, numFound: 1));
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http, retryDelay: _ => TimeSpan.Zero);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var series = await extractor.FetchMetricSeriesAsync("gdp_usd", catalog);

        Assert.Equal(2, handler.Calls);
        Assert.Single(series);
    }

    [Fact]
    public async Task PersistentServerError_ExhaustsRetries()
    {
        var handler = new SequenceHandler(
            HttpStatusCode.InternalServerError,
            HttpStatusCode.InternalServerError,
            HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http, retryDelay: _ => TimeSpan.Zero);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => extractor.FetchMetricSeriesAsync("gdp_usd", catalog));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task MixedValueKindsArePreserved()
    {
        const string json = """
            {"series":{"docs":[{"dimensions":{"country":"USA"},"period":["2020","2021","2022"],"value":[null,true,"1.5"]}]}}
            """;
        var handler = new SequenceHandler(json);
        using var http = new HttpClient(handler);
        var extractor = new DBnomicsExtractor(http);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var series = await extractor.FetchMetricSeriesAsync("gdp_usd", catalog);

        var values = Assert.Single(series).Values;
        Assert.Null(values[0]);
        Assert.Equal("True", values[1]);
        Assert.Equal("1.5", values[2]);
    }

    private static string Page(int count, int? numFound)
    {
        var docs = string.Join(",", Enumerable.Range(0, count).Select(i =>
            "{\"dimensions\": {\"country\": \"C" + i + "\"}, \"period\": [\"2020\"], \"value\": [1.0], \"series_name\": \"S" + i + "\"}"));
        var found = numFound is null ? string.Empty : "\"num_found\": " + numFound.Value + ",";
        return "{\"series\": { " + found + " \"docs\": [" + docs + "] }}";
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly string _json;

        public StubHandler(string json) => _json = json;

        public int Calls { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequestUri = request.RequestUri;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_json, Encoding.UTF8, "application/json"),
            };
            return Task.FromResult(response);
        }
    }

    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly Queue<object> _responses;

        public SequenceHandler(params object[] responses) => _responses = new Queue<object>(responses);

        public int Calls { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequestUri = request.RequestUri;
            if (!_responses.TryDequeue(out var next))
            {
                throw new InvalidOperationException("No canned response left.");
            }

            if (next is HttpStatusCode status)
            {
                return Task.FromResult(new HttpResponseMessage(status));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent((string)next, Encoding.UTF8, "application/json"),
            });
        }
    }
}
