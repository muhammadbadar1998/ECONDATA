using EconData.Core.Analytics;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Lake;
using Serilog;

namespace EconData.Tests;

/// <summary>
/// Gold readiness is more than file existence: a schema-only, empty, zero-byte, or
/// corrupt file must never be selected for serving. This is the guard that keeps
/// `extract --db` or a failed `lake build-gold` from becoming the analytics source.
/// </summary>
public class GoldReadinessTests : IDisposable
{
    private readonly string _dir;
    private readonly string _schemaPath;
    private readonly ILogger _logger = new LoggerConfiguration().CreateLogger();

    public GoldReadinessTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-ready-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _schemaPath = Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql");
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

    private GoldTier Gold(string name = "econdata.duckdb")
        => new(Path.Combine(_dir, "gold", name), _schemaPath, _logger);

    private static void Seed(GoldTier gold)
    {
        using var connection = gold.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val) " +
            "VALUES (1, 1, 1, '2024-01-01', '2024-12-31', 1)";
        command.ExecuteNonQuery();
    }

    [Fact]
    public void MissingFile_IsNotReady()
        => Assert.False(Gold().IsReady);

    [Fact]
    public void SchemaOnly_IsNotReady()
    {
        var gold = Gold();
        gold.EnsureSchema();
        Assert.False(gold.IsReady);
    }

    [Fact]
    public void EmptyFile_IsNotReady()
    {
        var gold = Gold();
        Directory.CreateDirectory(Path.GetDirectoryName(gold.DatabasePath)!);
        File.WriteAllText(gold.DatabasePath, string.Empty);
        Assert.False(gold.IsReady);
    }

    [Fact]
    public void CorruptFile_IsNotReady()
    {
        var gold = Gold();
        Directory.CreateDirectory(Path.GetDirectoryName(gold.DatabasePath)!);
        File.WriteAllText(gold.DatabasePath, "not a duckdb database");
        Assert.False(gold.IsReady);
    }

    [Fact]
    public void OneObservation_IsReady_AndLaterWritesInvalidateTheCache()
    {
        var gold = Gold();
        gold.EnsureSchema();
        Assert.False(gold.IsReady);

        Seed(gold);
        Assert.True(gold.IsReady);

        using var connection = gold.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM dbe_observations";
        command.ExecuteNonQuery();

        Assert.False(gold.IsReady);
    }

    [Fact]
    public void AutoMode_FallsBackToSqliteForSchemaOnlyGold()
    {
        var gold = Gold();
        gold.EnsureSchema();
        var sqlite = new SqliteConnectionFactory(Path.Combine(_dir, "vectors.db"));

        var analytics = new AnalyticsService(sqlite, gold, ServingStore.Auto);

        Assert.False(analytics.UsesGold);
    }

    [Fact]
    public void StrictGoldMode_RejectsSchemaOnlyGold()
    {
        var gold = Gold();
        gold.EnsureSchema();
        var sqlite = new SqliteConnectionFactory(Path.Combine(_dir, "vectors.db"));

        var error = Assert.Throws<InvalidOperationException>(
            () => new AnalyticsService(sqlite, gold, ServingStore.Gold));

        Assert.Contains("no gold database", error.Message, StringComparison.Ordinal);
        Assert.Contains("ECONDATA_SERVING_STORE=gold", error.Message, StringComparison.Ordinal);
    }
}
