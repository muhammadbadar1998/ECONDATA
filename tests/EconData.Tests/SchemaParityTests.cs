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
    public void FreshSchemaMatchesMigratedSchema()
    {
        var freshPath = _store.PathFor("fresh-schema.db");
        var migratedPath = _store.PathFor("migrated-schema.db");
        CreateLegacyVocabularyDatabase(migratedPath);

        Assert.True(new SchemaInitializer(new SqliteConnectionFactory(freshPath), _logger)
            .Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));
        Assert.True(new SchemaInitializer(new SqliteConnectionFactory(migratedPath), _logger)
            .Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));

        using var fresh = new SqliteConnection($"Data Source={freshPath}");
        using var migrated = new SqliteConnection($"Data Source={migratedPath}");
        fresh.Open();
        migrated.Open();

        Assert.Equal(SchemaFingerprint(fresh), SchemaFingerprint(migrated));
    }

    [Fact]
    public void AggregationConstraintExistsOnBothEngines()
    {
        var sqliteFactory = new SqliteConnectionFactory(_store.DatabasePath);
        Assert.True(new SchemaInitializer(sqliteFactory, _logger)
            .Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));
        var gold = new GoldTier(
            _store.PathFor("constraint.duckdb"),
            Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
            _logger);
        gold.EnsureSchema();

        using var sqlite = sqliteFactory.OpenReadOnly();
        using var sqliteCommand = sqlite.CreateCommand();
        sqliteCommand.CommandText = "SELECT sql FROM sqlite_master WHERE name = 'dbe_derived_observations';";
        var sqliteSql = Convert.ToString(sqliteCommand.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        Assert.Contains("aggregation_method IN ('sum', 'mean')", sqliteSql, StringComparison.Ordinal);

        using var duck = gold.OpenReadOnly();
        using var duckCommand = duck.CreateCommand();
        duckCommand.CommandText = "SELECT constraint_text FROM duckdb_constraints() WHERE table_name = 'dbe_derived_observations';";
        var constraints = new List<string>();
        using (var reader = duckCommand.ExecuteReader())
        {
            while (reader.Read())
            {
                constraints.Add(reader.GetString(0));
            }
        }

        Assert.Contains(constraints, text => text.Contains("aggregation_method", StringComparison.Ordinal));
    }

    private static void CreateLegacyVocabularyDatabase(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE dbe_entities (
                entity_id INTEGER PRIMARY KEY AUTOINCREMENT,
                entity_code TEXT NOT NULL UNIQUE,
                entity_name TEXT NOT NULL,
                entity_type TEXT NOT NULL DEFAULT 'country'
                    CHECK (entity_type IN ('country', 'aggregate', 'region', 'custom')),
                is_aggregate INTEGER NOT NULL DEFAULT 0,
                parent_entity_id INTEGER REFERENCES dbe_entities(entity_id) ON DELETE SET NULL,
                is_latest INTEGER NOT NULL DEFAULT 1,
                is_active INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
                updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
            );
            CREATE TABLE dbe_metrics (
                metric_id INTEGER PRIMARY KEY AUTOINCREMENT,
                metric_code TEXT NOT NULL UNIQUE,
                metric_name TEXT NOT NULL,
                category TEXT NOT NULL DEFAULT 'historical' CHECK (category IN ('historical', 'forecast')),
                frequency TEXT NOT NULL DEFAULT 'Annual' CHECK (frequency IN ('Annual', 'Quarterly', 'Monthly')),
                base_unit TEXT NOT NULL,
                unit_normalization TEXT,
                description TEXT,
                is_aggregatable INTEGER NOT NULL DEFAULT 0,
                aggregation_method TEXT,
                created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
                updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
            );
            """;
        command.ExecuteNonQuery();
    }

    private static List<string> SchemaFingerprint(SqliteConnection connection)
    {
        var lines = new List<string>();
        var objects = new List<(string Type, string Name)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT type, name FROM sqlite_master WHERE name LIKE 'dbe_%' OR name LIKE 'v_%' ORDER BY type, name";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                objects.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var (type, name) in objects)
        {
            lines.Add($"{type}:{name}");
            if (type == "table")
            {
                using var columns = connection.CreateCommand();
                columns.CommandText = $"PRAGMA table_info(\"{name}\")";
                using var reader = columns.ExecuteReader();
                while (reader.Read())
                {
                    lines.Add($"col:{reader.GetString(1)}|{reader.GetString(2)}|{reader.GetInt64(3)}|" +
                        $"{(reader.IsDBNull(4) ? string.Empty : reader.GetString(4))}|{reader.GetInt64(5)}");
                }

                using var foreignKeys = connection.CreateCommand();
                foreignKeys.CommandText = $"PRAGMA foreign_key_list(\"{name}\")";
                using var fkReader = foreignKeys.ExecuteReader();
                while (fkReader.Read())
                {
                    lines.Add($"fk:{fkReader.GetString(0)}|{fkReader.GetString(1)}|{fkReader.GetString(2)}|" +
                        $"{fkReader.GetString(3)}|{fkReader.GetString(4)}|{fkReader.GetString(5)}|{fkReader.GetString(6)}");
                }
            }
            else
            {
                using var columns = connection.CreateCommand();
                columns.CommandText = $"SELECT * FROM \"{name}\" LIMIT 0";
                using var reader = columns.ExecuteReader();
                lines.Add("cols:" + string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)));
            }
        }

        var indexes = new List<(string Name, string Table)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name, tbl_name FROM sqlite_master WHERE type = 'index' AND name LIKE 'idx_%' ORDER BY name";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                indexes.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var (name, table) in indexes)
        {
            lines.Add($"index:{table}:{name}");
            using var info = connection.CreateCommand();
            info.CommandText = $"PRAGMA index_info(\"{name}\")";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                lines.Add($"icol:{reader.GetInt64(0)}|{reader.GetString(2)}");
            }
        }

        return lines;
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
                'idx_dbe_observations_entity',
                'idx_dbe_observations_dates')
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
                "idx_dbe_observations_dates",
                "idx_dbe_observations_entity",
            },
            indexes);
    }

    [Fact]
    public void RedundantPrefixIndexesAreAbsent()
    {
        var factory = new SqliteConnectionFactory(_store.DatabasePath);
        Assert.True(new SchemaInitializer(factory, _logger).Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));

        using var connection = factory.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type = 'index'
              AND name IN (
                'idx_dbe_entities_code',
                'idx_dbe_entity_aliases_provider',
                'idx_dbe_metrics_code',
                'idx_dbe_sources_provider',
                'idx_dbe_entity_membership_aggregate',
                'idx_dbe_observations_metric',
                'idx_dbe_embeddings_key')
            """;
        using var reader = command.ExecuteReader();
        var found = new List<string>();
        while (reader.Read())
        {
            found.Add(reader.GetString(0));
        }

        Assert.Empty(found);
    }
}
