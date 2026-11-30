using EconData.Core.Data;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

public class SchemaInitializerTests : IDisposable
{
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public SchemaInitializerTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "econdata-schema-init-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new SqliteConnectionFactory(_dbPath);
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = _dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        GC.SuppressFinalize(this);
    }

    private static string SchemaPath => Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql");

    private void CreateLegacyPipelineRunsTable()
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE dbe_pipeline_runs (
                run_id INTEGER PRIMARY KEY AUTOINCREMENT,
                run_timestamp TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
                dag_id TEXT,
                task_id TEXT,
                metrics_extracted INTEGER NOT NULL,
                observations_upserted INTEGER NOT NULL,
                observations_skipped INTEGER NOT NULL DEFAULT 0,
                providers TEXT,
                source_ids TEXT,
                status TEXT NOT NULL,
                execution_seconds REAL NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    private bool HasTiersWritten()
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(dbe_pipeline_runs);";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), "tiers_written", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void Initialize_AddsTiersWrittenToLegacyDatabase()
    {
        CreateLegacyPipelineRunsTable();
        Assert.False(HasTiersWritten());

        var initialized = new SchemaInitializer(_factory, _logger).Initialize(SchemaPath);

        Assert.True(initialized);
        Assert.True(HasTiersWritten());
        Assert.True(new SchemaInitializer(_factory, _logger).Verify(out var message), message);
    }

    [Fact]
    public void Verify_FailsOnOldSchemaVersion()
    {
        var initializer = new SchemaInitializer(_factory, _logger);
        Assert.True(initializer.Initialize(SchemaPath));
        using (var connection = _factory.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE dbe_schema_meta SET value = '1' WHERE key = 'schema_version';";
            command.ExecuteNonQuery();
        }

        Assert.False(initializer.Verify(out var message));
        Assert.Contains("schema_version=1", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_FailsOnMissingView()
    {
        var initializer = new SchemaInitializer(_factory, _logger);
        Assert.True(initializer.Initialize(SchemaPath));
        using (var connection = _factory.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP VIEW v_dated_execution_snapshot;";
            command.ExecuteNonQuery();
        }

        Assert.False(initializer.Verify(out var message));
        Assert.Contains("v_dated_execution_snapshot", message, StringComparison.Ordinal);
    }

    [Fact]
    public void FreshSchema_DoesNotEnforceVocabularyChecks()
    {
        Assert.True(new SchemaInitializer(_factory, _logger).Initialize(SchemaPath));
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_entities (entity_code, entity_name, entity_type) VALUES ('X', 'X', 'new_type');
            INSERT INTO dbe_metrics (metric_code, metric_name, category, frequency, base_unit)
            VALUES ('new_metric', 'New metric', 'new_category', 'Hourly', 'U');
            """;

        var affected = command.ExecuteNonQuery();

        Assert.Equal(2, affected);
    }

    [Fact]
    public void FailedMigration_RollsBackAndLeavesBackup()
    {
        CreateLegacyVocabularyTables();
        using (var connection = new SqliteConnection($"Data Source={_dbPath}"))
        {
            connection.Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA foreign_keys = OFF;";
                pragma.ExecuteNonQuery();
            }

            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO dbe_entities (entity_code, entity_name, entity_type, parent_entity_id)
                    VALUES ('BAD', 'Bad', 'country', 999);
                """;
            command.ExecuteNonQuery();
        }

        var initialized = new SchemaInitializer(_factory, _logger).Initialize(SchemaPath);

        Assert.False(initialized);
        Assert.True(File.Exists(_dbPath + ".pre-v2.bak"));

        using var check = new SqliteConnection($"Data Source={_dbPath}");
        check.Open();
        using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM dbe_entities;";
        Assert.Equal(2, Convert.ToInt32(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Initialize_IsIdempotentOnAlreadyMigratedDatabase()
    {
        CreateLegacyPipelineRunsTable();
        var initializer = new SchemaInitializer(_factory, _logger);

        Assert.True(initializer.Initialize(SchemaPath));
        Assert.True(initializer.Initialize(SchemaPath));

        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM pragma_table_info('dbe_pipeline_runs') WHERE name = 'tiers_written';";
        Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Initialize_InvalidScriptReturnsFalse()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-invalid-" + Guid.NewGuid().ToString("N") + ".sql");
        File.WriteAllText(path, "CREATE TABLE this is not sql;");
        try
        {
            Assert.False(new SchemaInitializer(_factory, _logger).Initialize(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Initialize_MissingScriptReturnsFalse()
    {
        Assert.False(new SchemaInitializer(_factory, _logger).Initialize(Path.Combine(_dbPath, "missing.sql")));
    }

    private void CreateLegacyVocabularyTables()
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath}");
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
            INSERT INTO dbe_entities (entity_id, entity_code, entity_name, entity_type)
                VALUES (7, 'USA', 'United States', 'country');
            INSERT INTO dbe_metrics (metric_id, metric_code, metric_name, category, frequency, base_unit)
                VALUES (5, 'gdp_usd', 'GDP', 'historical', 'Annual', 'Current US$');
            """;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Initialize_MigratesLegacyVocabularyAndPreservesIds()
    {
        CreateLegacyVocabularyTables();

        Assert.True(new SchemaInitializer(_factory, _logger).Initialize(SchemaPath));

        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();

        using (var preserve = connection.CreateCommand())
        {
            preserve.CommandText =
                "SELECT (SELECT metric_id FROM dbe_metrics WHERE metric_code = 'gdp_usd'), " +
                "(SELECT entity_id FROM dbe_entities WHERE entity_code = 'USA');";
            using var reader = preserve.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(5, reader.GetInt32(0));
            Assert.Equal(7, reader.GetInt32(1));
        }

        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO dbe_entities (entity_code, entity_name, entity_type)
                    VALUES ('COMM_TEST', 'Test Commodity', 'commodity');
                INSERT INTO dbe_metrics (metric_code, metric_name, category, frequency, base_unit)
                    VALUES ('test_daily', 'Test Daily', 'commodity', 'Daily', 'Index');
                """;
            Assert.Equal(2, insert.ExecuteNonQuery());
        }

        using (var version = connection.CreateCommand())
        {
            version.CommandText = "SELECT value FROM dbe_schema_meta WHERE key = 'schema_version';";
            Assert.Equal("2", Convert.ToString(version.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.True(File.Exists(_dbPath + ".pre-v2.bak"));
        File.Delete(_dbPath + ".pre-v2.bak");
        Assert.True(new SchemaInitializer(_factory, _logger).Initialize(SchemaPath));
        Assert.False(File.Exists(_dbPath + ".pre-v2.bak"));
    }

}
