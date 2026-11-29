using System.Net;
using System.Net.Http.Json;
using EconData.Core.Analytics;
using EconData.Core.Calendar;
using EconData.Core.Configuration;
using EconData.Core.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace EconData.Web.Tests;

public class ApiEndpointsTests : IClassFixture<WebAppFixture>
{
    private readonly HttpClient _client;
    private readonly WebAppFixture _fixture;

    public ApiEndpointsTests(WebAppFixture fixture)
    {
        _fixture = fixture;
        _client = fixture.Client;
    }

    [Fact]
    public async Task GrowthInvalidKind_ReturnsBadRequest()
    {
        var response = await _client.GetAsync("/api/analytics/growth?metric=gdp_usd&entity=USA&kind=raw");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ProductionHost_BootsAndServesOverview()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/overview");

        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task GetCoverage_ReturnsNineMetrics_GdpUsdHasYearRange()
    {
        var coverage = await _client.GetFromJsonAsync<IReadOnlyList<MetricCoverage>>("/api/coverage");

        Assert.NotNull(coverage);
        Assert.Equal(MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")).Codes.Count, coverage!.Count);
        var gdpUsd = coverage.FirstOrDefault(c => c.MetricCode == "gdp_usd");
        Assert.NotNull(gdpUsd);
        Assert.NotNull(gdpUsd!.MinPeriod);
        Assert.NotNull(gdpUsd.MaxPeriod);
        Assert.Equal("2022-01-01", gdpUsd.MinPeriod);
        Assert.Equal("2024-01-01", gdpUsd.MaxPeriod);
        Assert.Equal(1, gdpUsd.EntityCount);
        Assert.Equal(3, gdpUsd.ObservationCount);

        foreach (var row in coverage.Where(c => c.MetricCode != "gdp_usd"))
        {
            Assert.Null(row.MinPeriod);
            Assert.Null(row.MaxPeriod);
            Assert.Equal(0, row.EntityCount);
            Assert.Equal(0, row.ObservationCount);
        }
    }

    [Fact]
    public async Task GetSeries_UsaGdpUsd_ReturnsThreePoints()
    {
        var series = await _client.GetFromJsonAsync<IReadOnlyList<SeriesPoint>>("/api/series?entity=USA&metric=gdp_usd");

        Assert.NotNull(series);
        Assert.Equal(3, series!.Count);
        Assert.Equal(100.0, series[0].Value);
        Assert.Equal(200.0, series[1].Value);
        Assert.Equal(300.0, series[2].Value);
        Assert.Equal("2022-01-01", series[0].Period);
        Assert.Equal("2023-01-01", series[1].Period);
        Assert.Equal("2024-01-01", series[2].Period);
    }

    [Fact]
    public async Task GetSeries_MissingParameters_Returns400()
    {
        var response = await _client.GetAsync("/api/series");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetSnapshot_UsaGdpUsd_ReturnsLatestValue300()
    {
        var snapshot = await _client.GetFromJsonAsync<IReadOnlyList<LatestSnapshotRow>>("/api/snapshot?entity=USA&metric=gdp_usd&limit=10");

        Assert.NotNull(snapshot);
        Assert.Single(snapshot!);
        Assert.Equal(300.0, snapshot![0].Value);
        Assert.Equal("USA", snapshot[0].CountryCode);
        Assert.Equal("gdp_usd", snapshot[0].MetricCode);
    }

    [Fact]
    public async Task GetEntities_ReturnsSeedEntitiesAndFilters()
    {
        var all = await _client.GetFromJsonAsync<IReadOnlyList<EntitySummary>>("/api/entities?limit=1000");
        Assert.NotNull(all);
        Assert.Equal(EntitySeed.Load(TestPaths.ConfigFile("entities.json")).Entities.Count, all!.Count);

        var usa = await _client.GetFromJsonAsync<IReadOnlyList<EntitySummary>>("/api/entities?q=CHN&limit=10");
        Assert.NotNull(usa);
        Assert.Single(usa!);
        Assert.Equal("CHN", usa![0].EntityCode);
    }

    [Fact]
    public async Task GetCalendar_ReturnsEventsAndRejectsInvertedWindow()
    {
        await _fixture.SeedCalendarEventAsync();

        var events = await _client.GetFromJsonAsync<List<EconomicCalendarEvent>>("/api/calendar?from=2024-01-01&to=2024-01-31");
        Assert.NotNull(events);
        Assert.Contains(events!, calendarEvent =>
            calendarEvent.EntityCode == "USA"
            && calendarEvent.EventName == "Consumer Price Index"
            && calendarEvent.Importance == 3);

        var filtered = await _client.GetFromJsonAsync<List<EconomicCalendarEvent>>(
            "/api/calendar?from=2024-01-01&to=2024-01-31&entity=DEU");
        Assert.Empty(filtered!);

        var bad = await _client.GetAsync("/api/calendar?from=2024-02-01&to=2024-01-01");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task GetRuns_ReturnsOneSuccessRun()
    {
        var runs = await _client.GetFromJsonAsync<IReadOnlyList<RunSummary>>("/api/runs?limit=50");

        Assert.NotNull(runs);
        Assert.Single(runs!);
        Assert.Equal("SUCCESS", runs![0].Status);
        Assert.Equal(1, runs[0].MetricsExtracted);
        Assert.Equal(3, runs[0].ObservationsUpserted);
    }

    [Fact]
    public async Task GetGrowth_ReturnsYearOverYearGrowth()
    {
        var growth = await _client.GetFromJsonAsync<IReadOnlyList<GrowthPoint>>("/api/analytics/growth?metric=gdp_usd&entity=USA&kind=yoy&periods=10");

        Assert.NotNull(growth);
        Assert.Equal(2, growth!.Count);
        var latest = growth[^1];
        Assert.Equal("2024-01-01", latest.Period);
        Assert.Equal(300.0, latest.Value);
        // (300 - 200) / 200 * 100 = 50%
        Assert.Equal(50.0, latest.GrowthPct);
    }

    [Fact]
    public async Task GetRanking_ReturnsTopMetric()
    {
        var ranking = await _client.GetFromJsonAsync<IReadOnlyList<RankingRow>>("/api/analytics/ranking?metric=gdp_usd&period=2024-01-01&direction=desc&limit=5");

        Assert.NotNull(ranking);
        Assert.Single(ranking!);
        Assert.Equal("USA", ranking[0].EntityCode);
        Assert.Equal("United States", ranking[0].EntityName);
        Assert.Equal(300.0, ranking[0].Value);
    }

    [Fact]
    public async Task GetCorrelation_ReturnsCorrelationWithItself()
    {
        var corr = await _client.GetFromJsonAsync<IReadOnlyList<CorrelationResult>>("/api/analytics/correlation?metricA=gdp_usd&metricB=gdp_usd&period=2024-01-01");

        Assert.NotNull(corr);
        Assert.Single(corr!);
        Assert.Equal("gdp_usd", corr![0].MetricCode1);
        Assert.Equal("gdp_usd", corr[0].MetricCode2);
        Assert.Equal("2024-01-01", corr[0].Period);
        Assert.Equal(1, corr[0].N);
        Assert.Equal(1.0, corr[0].Correlation);
    }

    [Fact]
    public async Task GetFreshness_ReturnsFreshnessInfo()
    {
        var freshness = await _client.GetFromJsonAsync<IReadOnlyList<FreshnessRecord>>("/api/analytics/freshness");

        Assert.NotNull(freshness);
        var gdp = freshness.FirstOrDefault(f => f.MetricCode == "gdp_usd");
        Assert.NotNull(gdp);
        Assert.Equal("2024-01-01", gdp!.LatestPeriod);
        Assert.Equal(3, gdp!.RowCount);
    }
}
