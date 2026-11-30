using EconData.Core.Aggregation;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

public class PipelineTierTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly LakePaths _lake;
    private readonly MetricsCatalog _catalog;
    private readonly EntitySeed _seed;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public PipelineTierTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-tiers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "econdata.db");
        _factory = new SqliteConnectionFactory(_dbPath);
        _lake = new LakePaths(Path.Combine(_dir, "lake"));
        _lake.EnsureDirectories();
        _catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        _seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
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

    private static string SchemaPath => Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql");

    private PipelineRunner Runner(ISeriesSource source, IDerivedAggregator? aggregator = null)
        => new(_catalog, _seed, _factory, SchemaPath, source, _logger, aggregator, _lake);

    [Fact]
    public async Task AllTiers_RunWritesBronzeAndSilver()
    {
        var runner = Runner(new FakeSource());

        var summary = await runner.RunAsync(new[] { "gdp_usd" }, loadToDb: false, PipelineTiers.All);

        Assert.True(summary.Succeeded);
        var bronze = new BronzeTier(_lake, _logger);
        var silver = new SilverTier(_lake, _logger);
        Assert.NotEmpty(bronze.BronzeFiles("gdp_usd"));
        Assert.True(silver.HasPartition("gdp_usd"));
    }

    [Fact]
    public async Task AllTiers_TwiceIsIdempotent()
    {
        var first = await Runner(new FakeSource()).RunAsync(new[] { "gdp_usd" }, loadToDb: false, PipelineTiers.All);
        Assert.True(first.Succeeded);

        var silverBefore = await new SilverTier(_lake, _logger).RowCountsAsync();

        var second = await Runner(new FakeSource()).RunAsync(new[] { "gdp_usd" }, loadToDb: false, PipelineTiers.All);
        Assert.True(second.Succeeded);

        Assert.Equal(silverBefore["gdp_usd"], (await new SilverTier(_lake, _logger).RowCountsAsync())["gdp_usd"]);
        Assert.Equal(silverBefore.Count, (await new SilverTier(_lake, _logger).RowCountsAsync()).Count);
    }

    [Fact]
    public async Task BronzeOnly_DoesNotWriteSilver()
    {
        var summary = await Runner(new FakeSource())
            .RunAsync(new[] { "gdp_usd" }, loadToDb: false, new PipelineTiers(true, false));

        Assert.True(summary.Succeeded);
        Assert.NotEmpty(new BronzeTier(_lake, _logger).BronzeFiles("gdp_usd"));
        Assert.False(new SilverTier(_lake, _logger).HasPartition("gdp_usd"));
    }

    [Fact]
    public async Task SilverOnly_DoesNotTouchBronze()
    {
        var summary = await Runner(new FakeSource())
            .RunAsync(new[] { "gdp_usd" }, loadToDb: false, new PipelineTiers(false, true));

        Assert.True(summary.Succeeded);
        Assert.Empty(new BronzeTier(_lake, _logger).BronzeFiles("gdp_usd"));
        Assert.True(new SilverTier(_lake, _logger).HasPartition("gdp_usd"));
    }

    [Fact]
    public async Task AggregationFailure_IsReported()
    {
        var runner = Runner(new FakeSource(), new ThrowingAggregator());

        var summary = await runner.RunAsync(new[] { "gdp_usd" }, loadToDb: true, PipelineTiers.All);

        Assert.Contains("aggregate:gdp_usd", summary.FailedMetrics);
        Assert.False(summary.Succeeded);
    }

    [Fact]
    public async Task LegacyPath_StillWritesSqliteAndNotLake()
    {
        var summary = await Runner(new FakeSource()).RunAsync(new[] { "gdp_usd" }, loadToDb: true);

        Assert.True(summary.Succeeded);
        using var db = _factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM dbe_observations";
        Assert.Equal(3, Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(new BronzeTier(_lake, _logger).BronzeFiles("gdp_usd"));
        Assert.False(new SilverTier(_lake, _logger).HasPartition("gdp_usd"));
    }

    [Fact]
    public void DefaultTiers_AreNoneSoLegacyRunsNeverTouchTheLake()
    {
        Assert.Equal(new PipelineTiers(false, false), PipelineTiers.None);
        Assert.Equal("B/S", PipelineTiers.All.Label);
        Assert.Equal("B", new PipelineTiers(true, false).Label);
        Assert.Equal("", PipelineTiers.None.Label);
    }

    private sealed class ThrowingAggregator : IDerivedAggregator
    {
        public DerivedResult Aggregate(
            IReadOnlyList<string> metricCodes,
            IReadOnlyList<MetricRecord> metrics,
            IReadOnlyDictionary<string, int> metricIds,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("boom");
    }
}
