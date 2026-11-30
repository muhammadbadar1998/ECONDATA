using EconData.Core.Analytics;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using EconData.Web.Services;
using Microsoft.Data.Sqlite;
using NLog;
using Xunit;

namespace EconData.Web.Tests;

public class WebReadModelTests : IDisposable
{
    private readonly string _dir;
    private readonly SqliteConnectionFactory _factory;
    private readonly AnalyticsService _analytics;
    private readonly LakeStatusService _lakeStatus;
    private readonly MutableTimeProvider _time = new();
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public WebReadModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-readmodel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _factory = new SqliteConnectionFactory(Path.Combine(_dir, "econdata.db"));

        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        new PipelineRunner(
            catalog,
            seed,
            _factory,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            new FakeSource(),
            _logger)
            .RunAsync(new[] { "gdp_usd" }, loadToDb: true)
            .GetAwaiter().GetResult();

        var lake = new LakePaths(Path.Combine(_dir, "lake"));
        lake.EnsureDirectories();
        var gold = new GoldTier(lake.GoldPath, Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"), _logger);
        _analytics = new AnalyticsService(_factory);
        _lakeStatus = new LakeStatusService(lake, gold, _logger);
    }

    private WebReadModel NewModel(TimeSpan? ttl = null) => new(_analytics, _lakeStatus, _time, ttl);

    [Fact]
    public async Task Reads_AllCachedSurfaces()
    {
        var model = NewModel();

        Assert.NotNull(await model.GetOverviewAsync());
        Assert.NotEmpty(await model.GetCoverageAsync());
        Assert.NotEmpty(await model.GetEntitiesAsync(null, null, 1000));
        Assert.NotEmpty(await model.GetSeriesAsync("USA", "gdp_usd"));
        Assert.NotEmpty(await model.GetSnapshotAsync("USA", "gdp_usd", null, 10));
        Assert.NotEmpty(await model.GetRunsAsync(50));
        Assert.NotEmpty(await model.GetFreshnessAsync());
        Assert.NotNull(await model.GetLakeStatusAsync());
    }

    [Fact]
    public async Task FilteredEntities_AreNotCached()
    {
        var model = NewModel();

        var first = await model.GetEntitiesAsync("CHN", null, 1000);
        var second = await model.GetEntitiesAsync("CHN", null, 1000);

        Assert.Single(first);
        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task NoCache_BypassesCache()
    {
        var model = NewModel();

        var first = await model.GetOverviewAsync();
        var second = await model.GetOverviewAsync(bypassCache: true);
        Assert.NotSame(first, second);

        Assert.NotNull(await model.GetOverviewAsync(bypassCache: true));
        Assert.NotEmpty(await model.GetCoverageAsync(bypassCache: true));
        Assert.NotEmpty(await model.GetEntitiesAsync(null, null, 1000, bypassCache: true));
        Assert.NotEmpty(await model.GetSeriesAsync("USA", "gdp_usd", bypassCache: true));
        Assert.NotEmpty(await model.GetSnapshotAsync("USA", "gdp_usd", null, 10, bypassCache: true));
        Assert.NotEmpty(await model.GetRunsAsync(50, bypassCache: true));
        Assert.NotEmpty(await model.GetFreshnessAsync(bypassCache: true));
        Assert.NotNull(await model.GetLakeStatusAsync(bypassCache: true));
    }

    [Fact]
    public async Task CachesUntilInvalidated()
    {
        var model = NewModel();

        var first = await model.GetOverviewAsync();
        var second = await model.GetOverviewAsync();
        Assert.Same(first, second);

        model.Invalidate();

        var third = await model.GetOverviewAsync();
        Assert.NotSame(second, third);
    }

    [Fact]
    public async Task ExpiresAfterTtl()
    {
        var ttl = TimeSpan.FromSeconds(10);
        var model = NewModel(ttl);

        var first = await model.GetOverviewAsync();
        _time.Advance(ttl + TimeSpan.FromSeconds(1));
        var second = await model.GetOverviewAsync();

        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task SingleFlight_SharesConcurrentLoads()
    {
        var model = NewModel();

        var results = await Task.WhenAll(model.GetCoverageAsync(), model.GetCoverageAsync());

        Assert.Same(results[0], results[1]);
    }

    [Fact]
    public async Task FailureIsNotCached()
    {
        var model = NewModel();
        using (var connection = _factory.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE dbe_pipeline_runs;";
            command.ExecuteNonQuery();
        }

        await Assert.ThrowsAnyAsync<Exception>(() => model.GetOverviewAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => model.GetOverviewAsync());
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

}
