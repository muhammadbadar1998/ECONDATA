using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using EconData.Web.Services;
using Serilog;

namespace EconData.Web.Tests;

public class PipelineJobExecutorTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly LakePaths _lake;
    private readonly MetricsCatalog _catalog;
    private readonly EntitySeed _seed;
    private readonly VectorStore _store;
    private readonly ILogger _logger = new LoggerConfiguration().CreateLogger();
    private readonly string _schemaPath = Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql");
    private readonly string _goldSchema = Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql");

    public PipelineJobExecutorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-exec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "econdata.db");
        _factory = new SqliteConnectionFactory(_dbPath);
        _lake = new LakePaths(Path.Combine(_dir, "lake"));
        _lake.EnsureDirectories();
        _catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        _seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        _store = new VectorStore(_factory, VecPath(), _logger);
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static string VecPath()
        => Path.Combine(TestPaths.RepoRoot, "native", "sqlite-vec", "linux-x64", "vec0.so");

    private PipelineJobExecutor Executor(
        ISeriesSource? source = null,
        string? vecPath = null,
        GoldTier? gold = null,
        LakePaths? lake = null)
        => new(
            _factory,
            new SchemaInitializer(_factory, _logger),
            _catalog,
            _seed,
            source ?? new FakeSource(),
            new FakeEmbedder(),
            vecPath is null ? _store : new VectorStore(_factory, vecPath, _logger),
            _schemaPath,
            _logger,
            lake ?? _lake,
            gold);

    private static JobRequest Request(JobKind kind, params string[] metrics) => new(
        kind,
        metrics.Length == 0 ? null : metrics,
        LoadToDb: true,
        Reembed: false,
        Bronze: false,
        Silver: false,
        Gold: false);

    private static Progress<JobProgressUpdate> Progress() => new(_ => { });

    [Fact]
    public async Task Check_BeforeInit_Fails_AfterInit_Succeeds()
    {
        var executor = Executor();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(Request(JobKind.Check), Progress(), CancellationToken.None));

        var init = await executor.ExecuteAsync(Request(JobKind.Init), Progress(), CancellationToken.None);
        Assert.True(init.Success);

        var check = await executor.ExecuteAsync(Request(JobKind.Check), Progress(), CancellationToken.None);
        Assert.True(check.Success);
        Assert.Contains("passed", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_WithUnavailableVecExtension_StillSucceeds()
    {
        var executor = Executor(vecPath: Path.Combine(_dir, "missing-vec.so"));

        var result = await executor.ExecuteAsync(Request(JobKind.Init), Progress(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("vector store unavailable", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extract_LoadsObservations_AndReportsProgress()
    {
        var executor = Executor();
        await executor.ExecuteAsync(Request(JobKind.Init), Progress(), CancellationToken.None);
        var updates = new List<JobProgressUpdate>();
        var progress = new Progress<JobProgressUpdate>(updates.Add);

        var result = await executor.ExecuteAsync(Request(JobKind.Extract, "gdp_usd"), progress, CancellationToken.None);

        Assert.True(result.Success);
        using var connection = _factory.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbe_observations";
        Assert.Equal(3, Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains(updates, update => update.Phase == "extract" && update.Current >= 0);
    }

    [Fact]
    public async Task Extract_NoValidMetrics_ReturnsUnsuccessful()
    {
        var result = await Executor().ExecuteAsync(Request(JobKind.Extract, "nope"), Progress(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("No valid metrics", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extract_FailingSource_Throws()
    {
        var executor = Executor(new ThrowingSource());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(Request(JobKind.Extract, "gdp_usd"), Progress(), CancellationToken.None));
    }

    [Fact]
    public async Task Vectorize_EmbedsDocuments()
    {
        var executor = Executor();
        await executor.ExecuteAsync(Request(JobKind.Init), Progress(), CancellationToken.None);

        var result = await executor.ExecuteAsync(Request(JobKind.Vectorize), Progress(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("Vectorization", result.Message, StringComparison.Ordinal);
        using var connection = _factory.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbe_embeddings";
        Assert.True(Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0);
    }

    [Fact]
    public async Task RunAll_InitializesExtractsAndVectorizes()
    {
        var result = await Executor().ExecuteAsync(Request(JobKind.RunAll, "gdp_usd"), Progress(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("Run all completed", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rebuild_WithoutLake_Fails()
    {
        var noLake = new PipelineJobExecutor(
            _factory,
            new SchemaInitializer(_factory, _logger),
            _catalog,
            _seed,
            new FakeSource(),
            new FakeEmbedder(),
            _store,
            _schemaPath,
            _logger);

        var result = await noLake.ExecuteAsync(Request(JobKind.Rebuild), Progress(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Lake not configured", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rebuild_WithoutSilver_Fails()
    {
        var result = await Executor().ExecuteAsync(Request(JobKind.Rebuild), Progress(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("No silver partitions", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rebuild_WithSilver_SwapsGold()
    {
        var silver = new SilverTier(_lake, _logger);
        await silver.WriteAsync("gdp_usd", new[]
        {
            new ObservationRecord(
                "USA",
                "United States",
                new DateOnly(2024, 1, 1),
                new DateOnly(2024, 12, 31),
                1.0,
                1.0,
                "USD",
                "2024",
                DateTimeOffset.UtcNow),
        });

        var result = await Executor().ExecuteAsync(Request(JobKind.Rebuild), Progress(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(File.Exists(_lake.GoldPath));
        Assert.True(new GoldTier(_lake.GoldPath, _goldSchema, _logger).IsReady);
    }

    [Fact]
    public async Task CancelledToken_ThrowsBeforeDoingWork()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Executor().ExecuteAsync(Request(JobKind.Check), Progress(), cts.Token));
    }

    [Fact]
    public async Task Init_WithMissingSchemaPath_Throws()
    {
        var executor = new PipelineJobExecutor(
            _factory,
            new SchemaInitializer(_factory, _logger),
            _catalog,
            _seed,
            new FakeSource(),
            new FakeEmbedder(),
            _store,
            Path.Combine(_dir, "missing-schema.sql"),
            _logger);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(Request(JobKind.Init), Progress(), CancellationToken.None));
    }

    [Fact]
    public async Task Rebuild_WithUnknownSilverPartition_ReportsValidationFailure()
    {
        var silver = new SilverTier(_lake, _logger);
        await silver.WriteAsync("unknown_metric", new[]
        {
            new ObservationRecord(
                "USA",
                "United States",
                new DateOnly(2024, 1, 1),
                new DateOnly(2024, 12, 31),
                1.0,
                1.0,
                "USD",
                "2024",
                DateTimeOffset.UtcNow),
        });

        var result = await Executor().ExecuteAsync(Request(JobKind.Rebuild), Progress(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("mismatch", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Rebuild_WithCorruptSilver_ReportsFailure()
    {
        var silver = new SilverTier(_lake, _logger);
        await silver.WriteAsync("gdp_usd", new[]
        {
            new ObservationRecord(
                "USA",
                "United States",
                new DateOnly(2024, 1, 1),
                new DateOnly(2024, 12, 31),
                1.0,
                1.0,
                "USD",
                "2024",
                DateTimeOffset.UtcNow),
        });
        await File.WriteAllTextAsync(_lake.SilverFile("gdp_usd"), "not parquet");

        var result = await Executor().ExecuteAsync(Request(JobKind.Rebuild), Progress(), CancellationToken.None);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task UnknownKind_ReturnsMessage()
    {
        var result = await Executor().ExecuteAsync(Request((JobKind)99), Progress(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Unknown job kind", result.Message, StringComparison.Ordinal);
    }

    private sealed class FakeSource : ISeriesSource
    {
        public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
            string metricCode,
            MetricsCatalog catalog,
            int limit = 1000,
            CancellationToken cancellationToken = default)
        {
            var series = new RawSeries(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2022", "2023", "2024" },
                new[] { "100", "200", "300" },
                "United States");
            return Task.FromResult<IReadOnlyList<RawSeries>>(new[] { series });
        }
    }

    private sealed class ThrowingSource : ISeriesSource
    {
        public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
            string metricCode,
            MetricsCatalog catalog,
            int limit = 1000,
            CancellationToken cancellationToken = default)
            => throw new HttpRequestException("upstream down");
    }

    private sealed class FakeEmbedder : IEmbedder
    {
        public int BatchSize => 8;

        public string Model => "fake";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<float[]>>(texts.Select((_, index) => Vector(index)).ToList());

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => Task.FromResult(Vector(0));

        private static float[] Vector(int seed)
        {
            var vector = new float[768];
            vector[seed % 768] = 1f;
            return vector;
        }
    }
}
