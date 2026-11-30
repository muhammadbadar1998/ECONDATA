using System.Globalization;
using EconData.Core.Ai;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Diagnostics;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using EconData.Core.Transform;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

public class DiagnosticsServiceTests : IDisposable
{
    private static readonly string[] Suffixes = { "", "-wal", "-shm" };
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public DiagnosticsServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "econdata-doctor-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new SqliteConnectionFactory(_dbPath);
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        foreach (var suffix in Suffixes)
        {
            var path = _dbPath + suffix;
            if (File.Exists(path)) File.Delete(path);
        }
        GC.SuppressFinalize(this);
    }

    private DiagnosticsService Create() => new(
        AppConfig.Load(TestPaths.RepoRoot),
        _factory,
        _logger);

    private void InitSchema()
    {
        new SchemaInitializer(_factory, _logger)
            .Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"));
    }

    [Fact]
    public async Task ReportsPassForHealthyDatabase()
    {
        InitSchema();
        var report = await Create().RunAsync();
        Assert.False(report.HasBlockers);
        Assert.Contains(report.Checks, c => c.Name == "integrity" && c.Diagnosis == Diagnosis.Pass);
        Assert.Contains(report.Checks, c => c.Name == "schema" && c.Diagnosis == Diagnosis.Pass);
        Assert.Contains(report.Checks, c => c.Name == "vector" && c.Diagnosis == Diagnosis.Pass);
        Assert.Contains(report.Checks, c => c.Name == "ollama" && c.Diagnosis == Diagnosis.Warn);
    }

    [Fact]
    public async Task WarnsWhenDatabaseMissing()
    {
        var report = await Create().RunAsync();
        Assert.False(report.HasBlockers);
        var db = report.Checks.Single(c => c.Name == "database");
        Assert.Equal(Diagnosis.Warn, db.Diagnosis);
    }

    [Fact]
    public async Task BlocksWhenDatabaseCorrupt()
    {
        File.WriteAllText(_dbPath, "not a sqlite database");
        var report = await Create().RunAsync();
        Assert.True(report.HasBlockers);
        Assert.Contains(report.Checks, c => c.Diagnosis == Diagnosis.Blocker);
    }

    [Fact]
    public async Task BlocksWhenVectorExtensionCannotLoad()
    {
        InitSchema();
        var fake = Path.Combine(Path.GetTempPath(), "vec0.so");
        File.WriteAllText(fake, "not an elf");
        var baseCfg = AppConfig.Load(TestPaths.RepoRoot);
        var cfg = new AppConfig
        {
            SqlitePath = baseCfg.SqlitePath,
            MetricsConfigPath = baseCfg.MetricsConfigPath,
            EntitiesConfigPath = baseCfg.EntitiesConfigPath,
            SqliteVecExtensionPath = fake,
        };
        var service = new DiagnosticsService(cfg, _factory, _logger);
        var report = await service.RunAsync();
        Assert.True(report.HasBlockers);
        Assert.Contains(report.Checks, c => c.Name == "vector" && c.Diagnosis == Diagnosis.Blocker);
        File.Delete(fake);
    }

    [Fact]
    public async Task DroppedSnapshotView_IsBlocker()
    {
        InitSchema();
        using (var connection = _factory.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP VIEW v_latest_metrics_snapshot;";
            command.ExecuteNonQuery();
        }

        var report = await Create().RunAsync();

        Assert.Contains(report.Checks, check => check.Name == "schema" && check.Diagnosis == Diagnosis.Blocker);
    }

    [Fact]
    public async Task FlagsStaleSnapshotView()
    {
        InitSchema();
        using (var conn = _factory.Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DROP VIEW IF EXISTS v_latest_metrics_snapshot; CREATE VIEW v_latest_metrics_snapshot AS SELECT 1 AS country_code, COALESCE(1,0) AS value;";
            cmd.ExecuteNonQuery();
        }
        var report = await Create().RunAsync();
        Assert.True(report.HasBlockers);
        Assert.Contains(report.Checks, c => c.Name == "schema" && c.Diagnosis == Diagnosis.Blocker);
    }

    [Fact]
    public async Task DoesNotMutateDatabase()
    {
        InitSchema();
        var rowsBefore = CountTables();
        await Create().RunAsync();
        var rowsAfter = CountTables();
        Assert.Equal(rowsBefore, rowsAfter);
    }

    [Fact]
    public async Task DoesNotMutateJournalMode()
    {
        InitSchema();
        using (var conn = _factory.Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode=DELETE;";
            cmd.ExecuteScalar();
        }

        await Create().RunAsync();

        using var verify = _factory.OpenReadOnly();
        using var cmd2 = verify.CreateCommand();
        cmd2.CommandText = "PRAGMA journal_mode;";
        var mode = Convert.ToString(cmd2.ExecuteScalar(), CultureInfo.InvariantCulture);
        Assert.Equal("delete", mode, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyDoesNotCreateMissingDatabase()
    {
        var missing = Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new SqliteConnectionFactory(missing);
        var init = new SchemaInitializer(factory, _logger);
        Assert.False(init.Verify(out var message));
        Assert.Contains("not found", message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public async Task ProbeFailuresAreWarnings()
    {
        InitSchema();
        var service = new DiagnosticsService(
            AppConfig.Load(TestPaths.RepoRoot),
            _factory,
            _logger,
            llmProbe: _ => throw new InvalidOperationException("boom"));
        var report = await service.RunAsync();
        var llm = report.Checks.Single(c => c.Name == "llm");
        Assert.Equal(Diagnosis.Warn, llm.Diagnosis);
        Assert.False(report.HasBlockers);
    }

    [Fact]
    public async Task ProbeTimeoutIsBounded()
    {
        InitSchema();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new DiagnosticsService(
            AppConfig.Load(TestPaths.RepoRoot),
            _factory,
            _logger,
            llmProbe: _ => gate.Task,
            probeTimeout: TimeSpan.FromMilliseconds(50));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var report = await service.RunAsync();
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
        var llm = report.Checks.Single(c => c.Name == "llm");
        Assert.Equal(Diagnosis.Warn, llm.Diagnosis);
        Assert.Contains("timed out", llm.Detail, StringComparison.OrdinalIgnoreCase);
        gate.TrySetResult(true);
    }

    [Fact]
    public async Task LakeCheckUsesExplicitRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "econdata-doctor-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var baseCfg = AppConfig.Load(TestPaths.RepoRoot);
            var cfg = new AppConfig
            {
                SqlitePath = baseCfg.SqlitePath,
                MetricsConfigPath = baseCfg.MetricsConfigPath,
                EntitiesConfigPath = baseCfg.EntitiesConfigPath,
                SqliteVecExtensionPath = baseCfg.SqliteVecExtensionPath,
                LakeDir = "lake",
            };

            var report = await new DiagnosticsService(cfg, _factory, _logger, root: root).RunAsync();

            var lake = report.Checks.Single(check => check.Name == "lake");
            Assert.Contains(Path.Combine(root, "lake"), lake.Detail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WarnsWhenLakeAbsent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "econdata-doctor-lake-" + Guid.NewGuid().ToString("N"));
        try
        {
            var report = await CreateWithLake(dir).RunAsync();
            var lake = report.Checks.Single(c => c.Name == "lake");
            Assert.Equal(Diagnosis.Warn, lake.Diagnosis);
            Assert.Contains("not built", lake.Detail, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task PassesWhenGoldIsPresent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "econdata-doctor-lake-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lakePaths = new LakePaths(Path.Combine(dir, "lake"));
            lakePaths.EnsureDirectories();
            var gold = new GoldTier(
                lakePaths.GoldPath,
                Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                _logger);
            gold.EnsureSchema();
            SeedGold(gold);

            var report = await CreateWithLake(lakePaths.LakeDir).RunAsync();
            var lake = report.Checks.Single(c => c.Name == "lake");
            Assert.Equal(Diagnosis.Pass, lake.Diagnosis);
            Assert.Contains("gold", lake.Detail, StringComparison.Ordinal);
            Assert.False(report.HasBlockers);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WarnsWhenGoldIsSchemaOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "econdata-doctor-lake-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lakePaths = new LakePaths(Path.Combine(dir, "lake"));
            lakePaths.EnsureDirectories();
            new GoldTier(
                    lakePaths.GoldPath,
                    Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                    _logger)
                .EnsureSchema();

            var report = await CreateWithLake(lakePaths.LakeDir).RunAsync();
            var lake = report.Checks.Single(c => c.Name == "lake");
            Assert.Equal(Diagnosis.Warn, lake.Diagnosis);
            Assert.Contains("not ready", lake.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.False(report.HasBlockers);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private static void SeedGold(GoldTier gold)
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var records = DataTransformer.CreateMetricsRecords(catalog);
        gold.SeedEntities(seed.Entities, seed.Aliases);
        gold.UpsertMetrics(records);
        var (ids, _) = gold.GetMetricAndSourceIds();
        gold.UpsertSources(records, ids);
        var (_, sources) = gold.GetMetricAndSourceIds();
        var observation = new ObservationRecord(
            "USA",
            "United States",
            new DateOnly(2020, 1, 1),
            new DateOnly(2020, 12, 31),
            1,
            1,
            "USD",
            "2020",
            DateTimeOffset.UtcNow);
        gold.UpsertObservations("gdp_usd", new[] { observation }, ids["gdp_usd"], sources["gdp_usd"]);
    }

    [Fact]
    public async Task WarnsWhenGoldObservationDriftsFromSqlite()
    {
        InitSchema();
        var schema = Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql");
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var records = DataTransformer.CreateMetricsRecords(catalog);
        var loader = new DatabaseLoader(_factory, schema, _logger);
        loader.SeedEntities(seed.Entities, seed.Aliases);
        loader.UpsertMetrics(records);
        var (sqliteIds, _) = loader.GetMetricAndSourceIds();
        loader.UpsertSources(records, sqliteIds);
        var (_, sqliteSources) = loader.GetMetricAndSourceIds();
        var observation = new ObservationRecord(
            "USA", "United States", new DateOnly(2020, 1, 1), new DateOnly(2020, 12, 31),
            1, 1, "USD", "2020", DateTimeOffset.UtcNow);
        loader.UpsertObservations("gdp_usd", new[] { observation }, sqliteIds["gdp_usd"], sqliteSources["gdp_usd"]);

        var dir = Path.Combine(Path.GetTempPath(), "econdata-doctor-drift-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lakePaths = new LakePaths(Path.Combine(dir, "lake"));
            lakePaths.EnsureDirectories();
            var gold = new GoldTier(lakePaths.GoldPath, Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"), _logger);
            gold.EnsureSchema();
            SeedGold(gold);
            using (var connection = gold.Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "UPDATE dbe_observations SET val = val + 1";
                command.ExecuteNonQuery();
            }

            var report = await CreateWithLake(lakePaths.LakeDir).RunAsync();
            var lake = report.Checks.Single(check => check.Name == "lake");
            Assert.Equal(Diagnosis.Warn, lake.Diagnosis);
            Assert.Contains("differ", lake.Detail, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WarnsWhenGoldPresentButUninitialized()
    {
        var dir = Path.Combine(Path.GetTempPath(), "econdata-doctor-lake-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lakePaths = new LakePaths(Path.Combine(dir, "lake"));
            lakePaths.EnsureDirectories();
            // gold file exists but is not a valid initialized DuckDB database
            File.WriteAllBytes(lakePaths.GoldPath, Array.Empty<byte>());

            var report = await CreateWithLake(lakePaths.LakeDir).RunAsync();
            var lake = report.Checks.Single(c => c.Name == "lake");
            Assert.Equal(Diagnosis.Warn, lake.Diagnosis);
            Assert.Contains("lake init", lake.Detail, StringComparison.Ordinal);
            Assert.False(report.HasBlockers);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WarnsAfterLakeInitOnEmptyGold()
    {
        var dir = Path.Combine(Path.GetTempPath(), "econdata-doctor-lake-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lakePaths = new LakePaths(Path.Combine(dir, "lake"));
            lakePaths.EnsureDirectories();
            new GoldTier(
                    lakePaths.GoldPath,
                    Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                    _logger)
                .EnsureSchema();
            // idempotent: initialize again
            new GoldTier(
                    lakePaths.GoldPath,
                    Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                    _logger)
                .EnsureSchema();

            var report = await CreateWithLake(lakePaths.LakeDir).RunAsync();
            var lake = report.Checks.Single(c => c.Name == "lake");
            Assert.Equal(Diagnosis.Warn, lake.Diagnosis);
            Assert.Contains("not ready", lake.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.False(report.HasBlockers);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task BlocksWhenConfigCannotBeLoaded()
    {
        var cfg = new AppConfig
        {
            SqlitePath = AppConfig.DefaultSqlitePath,
            MetricsConfigPath = Path.Combine(_dbPath, "missing-metrics.json"),
            EntitiesConfigPath = Path.Combine(_dbPath, "missing-entities.json"),
        };

        var report = await new DiagnosticsService(cfg, _factory, _logger).RunAsync();

        Assert.Contains(report.Checks, c => c.Name == "config" && c.Diagnosis == Diagnosis.Blocker);
    }

    [Fact]
    public async Task WarnsWhenSnapshotViewIsUnrecognized()
    {
        InitSchema();
        Execute("DROP VIEW v_latest_metrics_snapshot; CREATE VIEW v_latest_metrics_snapshot AS SELECT 1 AS v;");

        var report = await Create().RunAsync();

        Assert.Contains(report.Checks, c => c.Name == "schema" && c.Diagnosis == Diagnosis.Warn);
    }

    [Fact]
    public async Task BlocksWhenSnapshotViewIsStale()
    {
        InitSchema();
        Execute("DROP VIEW v_latest_metrics_snapshot; CREATE VIEW v_latest_metrics_snapshot AS SELECT COALESCE(1, 0) AS value;");

        var report = await Create().RunAsync();

        Assert.Contains(report.Checks, c => c.Name == "schema" && c.Diagnosis == Diagnosis.Blocker);
    }

    [Fact]
    public async Task BlocksWhenVectorTableExistsButExtensionIsMissing()
    {
        InitSchema();
        new EconData.Core.Catalog.VectorStore(
            _factory,
            Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath),
            _logger).EnsureVectorTable();
        var cfg = new AppConfig
        {
            SqlitePath = AppConfig.DefaultSqlitePath,
            MetricsConfigPath = AppConfig.DefaultMetricsConfigPath,
            EntitiesConfigPath = "config/entities.json",
            SqliteVecExtensionPath = "missing/vec0",
            LakeDir = "output/lake",
        };

        var report = await new DiagnosticsService(cfg, _factory, _logger).RunAsync();

        Assert.Contains(report.Checks, c => c.Name == "vector" && c.Diagnosis == Diagnosis.Blocker);
    }

    [Fact]
    public async Task ProbeFailuresBecomeWarnings()
    {
        var report = await new DiagnosticsService(
            AppConfig.Load(TestPaths.RepoRoot),
            _factory,
            _logger,
            new ThrowingEmbedder(),
            _ => throw new InvalidOperationException("probe boom")).RunAsync();

        Assert.Contains(report.Checks, c => c.Name == "ollama" && c.Diagnosis == Diagnosis.Warn);
        Assert.Contains(report.Checks, c => c.Name == "llm" && c.Diagnosis == Diagnosis.Warn);
    }

    private void Execute(string sql)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class ThrowingEmbedder : IEmbedder
    {
        public int BatchSize => 1;

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("embedding probe boom");

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("offline");

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("offline");
    }

    private DiagnosticsService CreateWithLake(string lakeDir)
    {
        var baseCfg = AppConfig.Load(TestPaths.RepoRoot);
        var cfg = new AppConfig
        {
            SqlitePath = baseCfg.SqlitePath,
            MetricsConfigPath = baseCfg.MetricsConfigPath,
            EntitiesConfigPath = baseCfg.EntitiesConfigPath,
            SqliteVecExtensionPath = baseCfg.SqliteVecExtensionPath,
            LakeDir = lakeDir,
        };
        return new DiagnosticsService(cfg, _factory, _logger);
    }

    private int CountTables()
    {
        using var conn = _factory.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name LIKE 'dbe_%';";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
