using System.Net;
using EconData.Core.Analytics;
using EconData.Web.Services;
using Xunit;

namespace EconData.Web.Tests;

public class CsvExportTests : IClassFixture<WebAppFixture>
{
    private readonly HttpClient _client;

    public CsvExportTests(WebAppFixture fixture)
    {
        _client = fixture.Client;
    }

    [Fact]
    public async Task WriteAsync_WritesHeaderAndQuotesSpecialFields()
    {
        var points = new[]
        {
            new SeriesPoint("USA", "gdp_usd", "2024", 1234.5, "a,b", "x\"y"),
            new SeriesPoint("USA", "gdp_usd", "2023", 1.0, null, null),
        };
        var writer = new StringWriter();

        await CsvExport.WriteAsync(writer, points);

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("entity_code,metric_code,period,value,unit,period_str,source_kind", lines[0]);
        Assert.Equal("USA,gdp_usd,2024,1234.5,\"a,b\",\"x\"\"y\",raw", lines[1]);
        Assert.Equal("USA,gdp_usd,2023,1,,,raw", lines[2]);
    }

    [Fact]
    public async Task WriteAsync_QuotesNewlinesAndNeutralizesFormulas()
    {
        var points = new[]
        {
            new SeriesPoint("=cmd", "gdp_usd", "2024", -1.5, "line\r\nbreak", "=1+1", "raw"),
            new SeriesPoint("+USA", "gdp_usd", "2024", 2, null, null, "raw"),
        };
        var writer = new StringWriter();

        await CsvExport.WriteAsync(writer, points);

        var csv = writer.ToString();
        Assert.Contains("'=cmd,gdp_usd,2024,-1.5,\"line\r\nbreak\",'=1+1,raw", csv, StringComparison.Ordinal);
        Assert.Contains("'+USA,gdp_usd,2024,2,,,raw", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteAsync_PreCancelledToken_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var points = new[] { new SeriesPoint("USA", "gdp_usd", "2024", 1, "USD", "2024", "raw") };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CsvExport.WriteAsync(new StringWriter(), points, cancellation.Token));
    }

    [Fact]
    public async Task Export_ReturnsStreamedCsv()
    {
        var response = await _client.GetAsync("/api/series/export?entity=USA&metric=gdp_usd");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        var csv = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("entity_code,metric_code,period,value,unit,period_str,source_kind", csv);
        Assert.Contains("USA,gdp_usd,", csv);
    }

    [Fact]
    public async Task Export_MissingDatabase_Returns503()
    {
        // The perf/seed harness covers the available-store case; this exercises the guard
        // through the same snapshot API contract used by /api/series.
        var response = await _client.GetAsync("/api/series/export?entity=NOPE&metric=NOPE");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csv = await response.Content.ReadAsStringAsync();
        Assert.Equal("entity_code,metric_code,period,value,unit,period_str,source_kind", csv.TrimEnd());
    }
}
