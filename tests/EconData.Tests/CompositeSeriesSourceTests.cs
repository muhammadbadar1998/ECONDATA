using System.Net;
using System.Text;
using EconData.Core.Configuration;
using EconData.Core.Extraction;

namespace EconData.Tests;

public class CompositeSeriesSourceTests
{
    private const string FredJson = """{"observations":[{"date":"2024-01-02","value":"70.5"}]}""";
    private const string EiaJson = """{"response":{"data":[{"period":"2024-01-05","value":123.4}]}}""";

    private static CompositeSeriesSource CreateSource(RoutingHandler handler, out HttpClient http)
    {
        http = new HttpClient(handler);
        return new CompositeSeriesSource(
            new DBnomicsExtractor(http, "https://dbn.test"),
            new FredExtractor(http, apiKey: "key", baseUrl: "https://fred.test"),
            new EiaExtractor(http, apiKey: "key", baseUrl: "https://eia.test"));
    }

    [Theory]
    [InlineData("gdp_usd", "dbn.test")]
    [InlineData("brent_crude_price_daily", "fred.test")]
    [InlineData("us_crude_oil_stocks", "eia.test")]
    public async Task RoutesMetricToItsProvider(string metricCode, string expectedHost)
    {
        var handler = new RoutingHandler();
        var source = CreateSource(handler, out var http);
        using (http)
        {
            await source.FetchMetricSeriesAsync(metricCode, MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")));
        }

        Assert.Equal(expectedHost, handler.LastHost);
    }

    [Fact]
    public async Task UnknownMetricThrows()
    {
        var handler = new RoutingHandler();
        var source = CreateSource(handler, out var http);
        using (http)
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                source.FetchMetricSeriesAsync("nope", MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"))));
        }
    }

    private sealed class RoutingHandler : HttpMessageHandler
    {
        public string? LastHost { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastHost = request.RequestUri!.Host;
            var json = LastHost switch
            {
                "fred.test" => FredJson,
                "eia.test" => EiaJson,
                _ => """{"series":{"docs":[]}}""",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
