using EconData.Core.Analytics;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Lake;
using NLog;

namespace EconData.Tests;

public sealed class AnalyticsParityFixture : IDisposable
{
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public AnalyticsParityFixture()
    {
        Store = new TempStore();
        Factory = new SqliteConnectionFactory(Store.DatabasePath);
        var lake = new LakePaths(Store.LakeRoot);
        lake.EnsureDirectories();
        GoldTier = new GoldTier(lake.GoldPath, Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"), _logger);

        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        new PipelineRunner(
            catalog,
            seed,
            Factory,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            new FakeSource(),
            _logger,
            lake: lake)
            .RunAsync(new[] { "gdp_usd" }, loadToDb: true, PipelineTiers.All)
            .GetAwaiter().GetResult();

        Sqlite = new AnalyticsService(Factory);
        Gold = new AnalyticsService(Factory, GoldTier, ServingStore.Gold);
    }

    public TempStore Store { get; }

    public SqliteConnectionFactory Factory { get; }

    public GoldTier GoldTier { get; }

    public AnalyticsService Sqlite { get; }

    public AnalyticsService Gold { get; }

    public void Dispose()
    {
        Sqlite.Dispose();
        Gold.Dispose();
        (_logger as IDisposable)?.Dispose();
        Store.Dispose();
    }
}

/// <summary>
/// Runs every public analytics method against a SQLite-only and a gold-backed service over
/// the same fixture and requires identical DTOs.
/// </summary>
public class AnalyticsQueryParityTests : IClassFixture<AnalyticsParityFixture>
{
    private readonly AnalyticsParityFixture _fixture;

    public AnalyticsQueryParityTests(AnalyticsParityFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void OverviewAndCoverageMatch()
    {
        var sqlite = _fixture.Sqlite;
        var gold = _fixture.Gold;

        Assert.Equal(
            sqlite.GetOverview() with { LastRunTimestamp = null },
            gold.GetOverview() with { LastRunTimestamp = null });
        Assert.Equal(sqlite.GetMetricCoverage(), gold.GetMetricCoverage());
    }

    [Fact]
    public void SeriesAndSnapshotMatch()
    {
        var sqlite = _fixture.Sqlite;
        var gold = _fixture.Gold;

        Assert.Equal(sqlite.GetSeries("USA", "gdp_usd"), gold.GetSeries("USA", "gdp_usd"));
        Assert.Equal(
            sqlite.GetSeriesForEntities("gdp_usd", new[] { "USA", "WLD", "OECD" }),
            gold.GetSeriesForEntities("gdp_usd", new[] { "USA", "WLD", "OECD" }));
        Assert.Equal(sqlite.GetSeriesForEntities("gdp_usd", Array.Empty<string>()), gold.GetSeriesForEntities("gdp_usd", Array.Empty<string>()));

        Assert.Equal(
            sqlite.GetLatestSnapshot(null, null, null, 100),
            gold.GetLatestSnapshot(null, null, null, 100));
        Assert.Equal(
            sqlite.GetLatestSnapshot("USA", "gdp_usd", null, 10),
            gold.GetLatestSnapshot("USA", "gdp_usd", null, 10));
        Assert.Equal(
            sqlite.GetLatestSnapshot(null, null, "historical", 10),
            gold.GetLatestSnapshot(null, null, "historical", 10));
        Assert.Equal(
            sqlite.RankEntities("gdp_usd", "desc", 10),
            gold.RankEntities("gdp_usd", "desc", 10));
    }

    [Fact]
    public void EntitiesRunsGrowthRankingCorrelationFreshnessMatch()
    {
        var sqlite = _fixture.Sqlite;
        var gold = _fixture.Gold;

        Assert.Equal(sqlite.GetEntities(null, null, 100), gold.GetEntities(null, null, 100));
        Assert.Equal(sqlite.GetEntities("United", null, 10), gold.GetEntities("United", null, 10));
        Assert.Equal(sqlite.GetEntities(null, "country", 100), gold.GetEntities(null, "country", 100));
        Assert.Equal(
            sqlite.GetRuns(10).Select(run => run with { RunTimestamp = string.Empty }),
            gold.GetRuns(10).Select(run => run with { RunTimestamp = string.Empty }));

        Assert.Equal(sqlite.GetGrowth("gdp_usd", "USA", "yoy", 10), gold.GetGrowth("gdp_usd", "USA", "yoy", 10));
        Assert.Equal(sqlite.GetGrowth("gdp_usd", "USA", "cagr", 10), gold.GetGrowth("gdp_usd", "USA", "cagr", 10));
        Assert.Equal(sqlite.GetGrowth("gdp_usd", "OECD", "yoy", 10), gold.GetGrowth("gdp_usd", "OECD", "yoy", 10));

        Assert.Equal(
            sqlite.GetRanking("gdp_usd", "2024-01-01", "desc", 100),
            gold.GetRanking("gdp_usd", "2024-01-01", "desc", 100));
        Assert.Equal(
            sqlite.GetCorrelation("gdp_usd", "gdp_usd", "2024-01-01"),
            gold.GetCorrelation("gdp_usd", "gdp_usd", "2024-01-01"));
        Assert.Equal(sqlite.GetFreshness(), gold.GetFreshness());
    }
}
