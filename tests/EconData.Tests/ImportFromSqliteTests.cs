using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

/// <summary>
/// One-way backfill from an existing SQLite database into DuckDB gold.
/// Uses natural keys only; SQLite surrogate ids must never leak into gold.
/// </summary>
public class ImportFromSqliteTests : IDisposable
{
    private readonly string _dir;
    private readonly SqliteConnectionFactory _sqlite;
    private readonly LakePaths _lake;
    private readonly GoldTier _gold;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    private static int EntityCount => EntitySeed.Load(TestPaths.ConfigFile("entities.json")).Entities.Count;
    private static int MetricCount => MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")).Codes.Count;

    public ImportFromSqliteTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _sqlite = new SqliteConnectionFactory(Path.Combine(_dir, "econdata.db"));
        _lake = new LakePaths(Path.Combine(_dir, "lake"));
        _lake.EnsureDirectories();
        _gold = new GoldTier(_lake.GoldPath, Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"), _logger);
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

    private void SeedSqlite()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        new PipelineRunner(
            catalog,
            seed,
            _sqlite,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            new FakeSource(),
            _logger)
            .RunAsync(new[] { "gdp_usd" }, loadToDb: true)
            .GetAwaiter().GetResult();
    }

    private long Scalar(string sql)
    {
        using var connection = _gold.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private long SqliteScalar(string sql)
    {
        using var connection = _sqlite.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void ImportsRegistriesAndObservationsAndIsIdempotent()
    {
        SeedSqlite();
        _gold.EnsureSchema();

        _gold.ImportFromSqlite(_sqlite);

        Assert.Equal(EntityCount, Scalar("SELECT COUNT(*) FROM dbe_entities"));
        Assert.Equal(MetricCount, Scalar("SELECT COUNT(*) FROM dbe_metrics"));
        Assert.Equal(MetricCount, Scalar("SELECT COUNT(*) FROM dbe_sources"));
        Assert.Equal(3, Scalar("SELECT COUNT(*) FROM dbe_observations"));

        // Values and natural-key joins survive the id remapping.
        Assert.Equal(300.0, Scalar(
            "SELECT o.val FROM dbe_observations o " +
            "JOIN dbe_entities e ON e.entity_id = o.entity_id " +
            "JOIN dbe_metrics m ON m.metric_id = o.metric_id " +
            "WHERE e.entity_code = 'USA' AND m.metric_code = 'gdp_usd' AND o.start_date = '2024-01-01'"));

        // Second import changes nothing.
        _gold.ImportFromSqlite(_sqlite);
        Assert.Equal(EntityCount, Scalar("SELECT COUNT(*) FROM dbe_entities"));
        Assert.Equal(MetricCount, Scalar("SELECT COUNT(*) FROM dbe_metrics"));
        Assert.Equal(MetricCount, Scalar("SELECT COUNT(*) FROM dbe_sources"));
        Assert.Equal(3, Scalar("SELECT COUNT(*) FROM dbe_observations"));
    }

    [Fact]
    public void DryRun_WritesNothingToGold()
    {
        SeedSqlite();
        _gold.EnsureSchema();

        var summary = _gold.ImportFromSqlite(_sqlite, dryRun: true);

        Assert.True(summary.DryRun);
        // Gold is untouched even though the source is populated.
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM dbe_entities"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM dbe_metrics"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM dbe_sources"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM dbe_observations"));
        // Source counts are real, not aliases of the empty gold state.
        Assert.Equal(EntityCount, summary.EntitiesSource);
        Assert.Equal(MetricCount, summary.MetricsSource);
        Assert.Equal(MetricCount, summary.SourcesSource);
        Assert.Equal(3, summary.ObservationsSource);
        Assert.Equal(0, summary.ObservationsGold);
        Assert.False(summary.IsMatch);
    }

    [Fact]
    public void MismatchedSource_ReportsAndLeavesLiveGoldUntouched()
    {
        SeedSqlite();
        _gold.EnsureSchema();

        using (var connection = _sqlite.Open())
        {
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA foreign_keys = OFF";
                pragma.ExecuteNonQuery();
            }

            int entityId;
            int sourceId;
            using (var lookup = connection.CreateCommand())
            {
                lookup.CommandText = "SELECT (SELECT entity_id FROM dbe_entities LIMIT 1), (SELECT source_id FROM dbe_sources LIMIT 1)";
                using var reader = lookup.ExecuteReader();
                reader.Read();
                entityId = reader.GetInt32(0);
                sourceId = reader.GetInt32(1);
            }

            using var insert = connection.CreateCommand();
            insert.CommandText =
                "INSERT INTO dbe_observations " +
                "(metric_id, entity_id, source_id, start_date, end_date, val, unit, period_str, extracted_at) " +
                "VALUES (999999, @e, @s, '2020-01-01', '2020-12-31', 1, 'U', '2020', '2024-01-01T00:00:00Z')";
            insert.Parameters.AddWithValue("@e", entityId);
            insert.Parameters.AddWithValue("@s", sourceId);
            insert.ExecuteNonQuery();
        }

        var summary = _gold.ImportFromSqlite(_sqlite);

        Assert.False(summary.IsMatch);
        Assert.Equal(4, summary.ObservationsSource);
        Assert.Equal(3, summary.ObservationsGold);
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM dbe_observations"));
    }

    [Fact]
    public void Import_ReportsSourceVersusGoldParity()
    {
        SeedSqlite();
        _gold.EnsureSchema();

        var summary = _gold.ImportFromSqlite(_sqlite);

        Assert.True(summary.IsMatch);
        Assert.Equal(EntityCount, summary.EntitiesSource);
        Assert.Equal(EntityCount, summary.EntitiesGold);
        Assert.Equal(MetricCount, summary.MetricsSource);
        Assert.Equal(MetricCount, summary.MetricsGold);
        Assert.Equal(MetricCount, summary.SourcesSource);
        Assert.Equal(MetricCount, summary.SourcesGold);
        Assert.Equal(3, summary.ObservationsSource);
        Assert.Equal(3, summary.ObservationsGold);
        Assert.Equal(summary.AliasesSource, summary.AliasesGold);
        Assert.Equal(summary.MembershipsSource, summary.MembershipsGold);
        Assert.Equal(summary.SynonymsSource, summary.SynonymsGold);
        Assert.Equal(summary.DerivedSource, summary.DerivedGold);
        Assert.Equal(summary.RunsSource, summary.RunsGold);
        Assert.NotEqual(0, summary.AliasesSource);
        Assert.NotEqual(0, summary.MembershipsSource);
        Assert.NotEqual(0, summary.SynonymsSource);
        Assert.NotEqual(0, summary.DerivedSource);
        Assert.NotEqual(0, summary.RunsSource);
        Assert.Equal(
            SqliteScalar("SELECT COUNT(*) FROM dbe_entities WHERE is_active = 1"),
            Scalar("SELECT COUNT(*) FROM dbe_entities WHERE is_active = 1"));
        Assert.Empty(summary.MismatchKeys);
    }

    [Fact]
    public void CorruptedGoldValues_ReportChecksumMismatch()
    {
        SeedSqlite();
        var stage = new GoldTier(
            Path.Combine(_dir, "stage.duckdb"),
            Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
            _logger);
        Assert.True(stage.ImportFromSqlite(_sqlite).IsMatch);

        using (var connection = stage.Open())
        {
            using (var observations = connection.CreateCommand())
            {
                observations.CommandText = "UPDATE dbe_observations SET val = val + 1";
                observations.ExecuteNonQuery();
            }

            using (var derived = connection.CreateCommand())
            {
                derived.CommandText = "UPDATE dbe_derived_observations SET val = val + 1";
                derived.ExecuteNonQuery();
            }
        }

        using var source = _sqlite.OpenReadOnly();
        var mismatches = stage.Mismatches(source);

        Assert.Contains(mismatches, mismatch => mismatch.Contains("observation value checksum", StringComparison.Ordinal));
        Assert.Contains(mismatches, mismatch => mismatch.Contains("derived value checksum", StringComparison.Ordinal));
    }

    [Fact]
    public void ValueChecksum_CanonicalizesNullsAndNumbers()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var first = GoldTier.ValueChecksum(connection, "SELECT NULL, 1.5, 2");
        var second = GoldTier.ValueChecksum(connection, "SELECT NULL, 1.5, 2");
        var different = GoldTier.ValueChecksum(connection, "SELECT NULL, 1.5, 3");

        Assert.Equal(first, second);
        Assert.NotEqual(first, different);
        Assert.Equal(64, first.Length);
    }

    [Fact]
    public void FailedImport_LeavesLiveGoldUntouched()
    {
        SeedSqlite();
        Assert.True(_gold.ImportFromSqlite(_sqlite).IsMatch);
        var before = Scalar("SELECT COUNT(*) FROM dbe_observations");

        using (var connection = _sqlite.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE dbe_entity_aliases";
            command.ExecuteNonQuery();
        }

        Assert.ThrowsAny<Exception>(() => _gold.ImportFromSqlite(_sqlite));
        Assert.True(_gold.IsReady);
        Assert.Equal(before, Scalar("SELECT COUNT(*) FROM dbe_observations"));
    }

    [Fact]
    public async Task WriteSilver_ThenBuildGold_ReproducesObservations()
    {
        SeedSqlite();
        _gold.EnsureSchema();
        _gold.ImportFromSqlite(_sqlite);

        var silver = new SilverTier(_lake, _logger);
        var counts = await _gold.WriteSilverFromSqliteAsync(_sqlite, silver);

        Assert.True(silver.HasPartition("gdp_usd"));
        Assert.Equal(3, counts["gdp_usd"]);

        // A fresh gold file rebuilt from the backfilled silver must match.
        var rebuilt = new GoldTier(
            Path.Combine(_dir, "rebuilt.duckdb"),
            Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
            _logger);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var rebuiltCounts = await rebuilt.RebuildFromSilverAsync(seed, catalog, silver, new[] { "gdp_usd" });

        Assert.Equal(3, rebuiltCounts["gdp_usd"]);
    }

}
