using EconData.Core.Analytics;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using NLog;

namespace EconData.Tests;

/// <summary>
/// Derived rows are part of the analytics read surface: growth/correlation/series include
/// aggregates, ranking still excludes aggregate entities, and freshness stays raw-only.
/// </summary>
public class AnalyticsDerivedTests : IDisposable
{
    private readonly TempStore _store = new();
    private readonly AnalyticsService _analytics;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public AnalyticsDerivedTests()
    {
        var factory = new SqliteConnectionFactory(_store.DatabasePath);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        new PipelineRunner(
            catalog,
            seed,
            factory,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            new FakeSource(),
            _logger)
            .RunAsync(new[] { "gdp_usd" }, loadToDb: true)
            .GetAwaiter().GetResult();

        _analytics = new AnalyticsService(factory);
    }

    public void Dispose()
    {
        _analytics.Dispose();
        (_logger as IDisposable)?.Dispose();
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void SeriesGrowthAndCorrelationIncludeDerivedAggregates()
    {
        var series = _analytics.GetSeries("OECD", "gdp_usd");
        Assert.NotEmpty(series);
        Assert.All(series, point => Assert.Equal("derived", point.SourceKind));

        Assert.NotEmpty(_analytics.GetGrowth("gdp_usd", "OECD", "yoy", 10));
        Assert.NotEmpty(_analytics.GetCorrelation("gdp_usd", "gdp_usd", "2024-01-01"));
    }

    [Fact]
    public void RankingExcludesAggregateEntities()
    {
        var rows = _analytics.GetRanking("gdp_usd", "2024-01-01", "desc", 100);

        Assert.DoesNotContain(rows, row => row.EntityCode == "OECD");
        Assert.Contains(rows, row => row.EntityCode == "USA");
    }

    [Fact]
    public void FreshnessStaysRawOnly()
    {
        var gdp = Assert.Single(_analytics.GetFreshness(), item => item.MetricCode == "gdp_usd");

        Assert.Equal(3, gdp.RowCount);
    }
}
