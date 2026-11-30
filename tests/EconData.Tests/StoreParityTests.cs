using System.Globalization;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Lake;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

/// <summary>
/// Seeds the same fixture through both stores and asserts the structured read surface is
/// identical on natural keys (surrogate ids are store-local by design).
/// </summary>
public class StoreParityTests : IDisposable
{
    private readonly TempStore _store = new();
    private readonly SqliteConnectionFactory _sqlite;
    private readonly GoldTier _gold;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public StoreParityTests()
    {
        _sqlite = new SqliteConnectionFactory(_store.DatabasePath);
        var lake = new LakePaths(_store.LakeRoot);
        lake.EnsureDirectories();
        _gold = new GoldTier(lake.GoldPath, Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"), _logger);

        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        new PipelineRunner(
            catalog,
            seed,
            _sqlite,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            new FakeSource(),
            _logger,
            lake: lake)
            .RunAsync(new[] { "gdp_usd" }, loadToDb: true, PipelineTiers.All)
            .GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    private List<string> SqliteRows(string sql)
    {
        using var connection = _sqlite.OpenReadOnly();
        return ReadRows(connection, sql);
    }

    private List<string> GoldRows(string sql)
    {
        using var connection = _gold.OpenReadOnly();
        return ReadRows(connection, sql);
    }

    private static List<string> ReadRows(System.Data.Common.DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            var values = new string[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                values[i] = reader.IsDBNull(i)
                    ? "NULL"
                    : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)!;
            }

            rows.Add(string.Join("\u001f", values));
        }

        return rows;
    }

    [Fact]
    public void RegistriesMatchOnNaturalKeys()
    {
        const string entities = """
            SELECT e.entity_code, e.entity_name, e.entity_type, e.is_aggregate, p.entity_code
            FROM dbe_entities e
            LEFT JOIN dbe_entities p ON p.entity_id = e.parent_entity_id
            ORDER BY e.entity_code
            """;
        const string metrics = """
            SELECT metric_code, metric_name, category, frequency, base_unit, is_aggregatable, aggregation_method
            FROM dbe_metrics
            ORDER BY metric_code
            """;
        const string memberships = """
            SELECT a.entity_code, m.entity_code
            FROM dbe_entity_membership mem
            JOIN dbe_entities a ON a.entity_id = mem.aggregate_entity_id
            JOIN dbe_entities m ON m.entity_id = mem.member_entity_id
            ORDER BY a.entity_code, m.entity_code
            """;

        Assert.Equal(SqliteRows(entities), GoldRows(entities));
        Assert.Equal(SqliteRows(metrics), GoldRows(metrics));
        Assert.Equal(SqliteRows(memberships), GoldRows(memberships));
    }

    [Fact]
    public void ObservationsMatchOnNaturalKeys()
    {
        const string observations = """
            SELECT m.metric_code, e.entity_code, o.start_date, o.end_date, o.val
            FROM dbe_observations o
            JOIN dbe_metrics m ON m.metric_id = o.metric_id
            JOIN dbe_entities e ON e.entity_id = o.entity_id
            ORDER BY m.metric_code, e.entity_code, o.start_date, o.end_date
            """;
        const string derived = """
            SELECT m.metric_code, e.entity_code, o.start_date, o.end_date, o.val, o.member_count, o.covered_count
            FROM dbe_derived_observations o
            JOIN dbe_metrics m ON m.metric_id = o.metric_id
            JOIN dbe_entities e ON e.entity_id = o.entity_id
            ORDER BY m.metric_code, e.entity_code, o.start_date, o.end_date
            """;

        var sqlite = SqliteRows(observations);
        Assert.NotEmpty(sqlite);
        Assert.Equal(sqlite, GoldRows(observations));
        Assert.Equal(SqliteRows(derived), GoldRows(derived));
    }

    [Fact]
    public async Task MultiChunkWritesAndUpdatesAreIdempotent()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var runner = new PipelineRunner(
            catalog,
            seed,
            _sqlite,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            new FakeSource(),
            _logger,
            lake: new LakePaths(_store.LakeRoot));

        var second = await runner.RunAsync(new[] { "gdp_usd" }, loadToDb: true, PipelineTiers.All);

        Assert.Empty(second.FailedMetrics);
        Assert.Equal(SqliteRows("SELECT count(*) FROM dbe_observations"), GoldRows("SELECT count(*) FROM dbe_observations"));
        Assert.Equal(SqliteRows("SELECT count(*) FROM dbe_derived_observations"), GoldRows("SELECT count(*) FROM dbe_derived_observations"));
    }
}
