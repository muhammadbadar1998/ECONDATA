using System.Data.Common;
using EconData.Core.Data;
using EconData.Core.Lake;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

/// <summary>
/// The SQLite store and DuckDB gold expose the same shared read surface: table/view names
/// (minus SQLite-only embeddings) and their columns. SQLite-only artifacts are named.
/// </summary>
public class SchemaParityTests : IDisposable
{
    private static readonly string[] SqliteOnly = { "dbe_embeddings", "dbe_embeddings_vec" };

    private readonly TempStore _store = new();
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    private static List<string> Names(DbConnection connection, string type)
    {
        var isDuck = connection is DuckDB.NET.Data.DuckDBConnection;
        using var command = connection.CreateCommand();
        command.CommandText = (isDuck, type) switch
        {
            (true, "table") => "SELECT table_name FROM duckdb_tables() WHERE table_name LIKE 'dbe_%' ORDER BY table_name",
            (true, _) => "SELECT view_name FROM duckdb_views() WHERE view_name LIKE 'v\\_%' ESCAPE '\\' ORDER BY view_name",
            (false, "table") => "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE 'dbe_%' ORDER BY name",
            _ => "SELECT name FROM sqlite_master WHERE type = 'view' AND name LIKE 'v\\_%' ESCAPE '\\' ORDER BY name",
        };
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static List<string> Columns(DbConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM \"{name}\" LIMIT 0";
        using var reader = command.ExecuteReader();
        return Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
    }

    [Fact]
    public void SharedTablesAndViewsHaveIdenticalColumns()
    {
        var sqliteFactory = new SqliteConnectionFactory(_store.DatabasePath);
        Assert.True(new SchemaInitializer(sqliteFactory, _logger).Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));

        var gold = new GoldTier(
            _store.PathFor("parity.duckdb"),
            Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
            _logger);
        gold.EnsureSchema();

        using var sqlite = sqliteFactory.OpenReadOnly();
        using var duck = gold.OpenReadOnly();

        var sqliteTables = Names(sqlite, "table").Except(SqliteOnly).ToList();
        var duckTables = Names(duck, "table");
        Assert.Equal(sqliteTables, duckTables);
        foreach (var table in sqliteTables)
        {
            Assert.Equal(Columns(sqlite, table), Columns(duck, table));
        }

        var sqliteViews = Names(sqlite, "view");
        var duckViews = Names(duck, "view");
        Assert.Equal(sqliteViews, duckViews);
        foreach (var view in sqliteViews)
        {
            Assert.Equal(Columns(sqlite, view), Columns(duck, view));
        }
    }

    [Fact]
    public void CriticalObservationIndexesExist()
    {
        var factory = new SqliteConnectionFactory(_store.DatabasePath);
        Assert.True(new SchemaInitializer(factory, _logger).Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));

        using var connection = factory.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type = 'index'
              AND name IN (
                'idx_dbe_observations_metric',
                'idx_dbe_observations_entity',
                'idx_dbe_observations_dates',
                'idx_dbe_entity_membership_aggregate')
            ORDER BY name
            """;
        using var reader = command.ExecuteReader();
        var indexes = new List<string>();
        while (reader.Read())
        {
            indexes.Add(reader.GetString(0));
        }

        Assert.Equal(
            new[]
            {
                "idx_dbe_entity_membership_aggregate",
                "idx_dbe_observations_dates",
                "idx_dbe_observations_entity",
                "idx_dbe_observations_metric",
            },
            indexes);
    }
}
