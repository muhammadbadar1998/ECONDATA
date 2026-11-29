using System.Globalization;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Core.Data;

/// <summary>Applies the SQLite DDL script and verifies the resulting database.</summary>
public sealed class SchemaInitializer
{
    private readonly SqliteConnectionFactory _factory;
    private readonly ILogger _logger;

    public SchemaInitializer(SqliteConnectionFactory factory, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(logger);
        _factory = factory;
        _logger = logger;
    }

    public bool Initialize(string schemaScriptPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaScriptPath);
        if (!File.Exists(schemaScriptPath))
        {
            _logger.Error("DDL schema script not found at path: {Path}", schemaScriptPath);
            return false;
        }

        var script = File.ReadAllText(schemaScriptPath);
        _logger.Info("Initializing dbe schema from {Path}...", schemaScriptPath);
        try
        {
            using var connection = _factory.Open();
            // Vocabulary rebuilds run before the DDL script: it recreates the snapshot
            // views that depend on the rebuilt tables.
            Migrate(connection);
            using var command = connection.CreateCommand();
            command.CommandText = script;
            command.ExecuteNonQuery();
            _logger.Info("Database schema successfully initialized with dbe_* tables.");
            return true;
        }
        catch (SqliteException ex)
        {
            _logger.Error(ex, "Failed to initialize database schema.");
            return false;
        }
    }

    /// <summary>
    /// Additive migrations for databases created before a column or CHECK vocabulary
    /// existed. Runs every step independently; never early-returns. Table rebuilds use the
    /// standard foreign-keys-off sequence and preserve primary keys and references.
    /// </summary>
    private static void Migrate(SqliteConnection connection)
    {
        if (TableExists(connection, "dbe_pipeline_runs")
            && !HasColumn(connection, "dbe_pipeline_runs", "tiers_written"))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE dbe_pipeline_runs ADD COLUMN tiers_written TEXT;";
            command.ExecuteNonQuery();
        }

        if (NeedsVocabulary(connection, "dbe_entities", "'commodity'"))
        {
            RebuildEntities(connection);
        }

        if (NeedsVocabulary(connection, "dbe_metrics", "'Daily'"))
        {
            RebuildMetrics(connection);
        }
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @table;";
        command.Parameters.AddWithValue("@table", table);
        return command.ExecuteScalar() is not null;
    }

    private static bool NeedsVocabulary(SqliteConnection connection, string table, string marker)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @table;";
        command.Parameters.AddWithValue("@table", table);
        var sql = command.ExecuteScalar() as string;
        return sql is not null && !sql.Contains(marker, StringComparison.OrdinalIgnoreCase);
    }

    private static void RebuildEntities(SqliteConnection connection)
    {
        const string script = """
            BEGIN;
            DROP VIEW IF EXISTS v_latest_metrics_snapshot;
            DROP VIEW IF EXISTS v_dated_execution_snapshot;
            DROP VIEW IF EXISTS v_observations_all;
            CREATE TABLE dbe_entities_new (
                entity_id INTEGER PRIMARY KEY AUTOINCREMENT,
                entity_code TEXT NOT NULL UNIQUE,
                entity_name TEXT NOT NULL,
                entity_type TEXT NOT NULL DEFAULT 'country'
                    CHECK (entity_type IN ('country', 'aggregate', 'region', 'custom', 'commodity')),
                is_aggregate INTEGER NOT NULL DEFAULT 0,
                parent_entity_id INTEGER REFERENCES dbe_entities(entity_id) ON DELETE SET NULL,
                is_latest INTEGER NOT NULL DEFAULT 1,
                is_active INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
                updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
            );
            INSERT INTO dbe_entities_new
                (entity_id, entity_code, entity_name, entity_type, is_aggregate, parent_entity_id, is_latest, is_active, created_at, updated_at)
            SELECT
                entity_id, entity_code, entity_name, entity_type, is_aggregate, parent_entity_id, is_latest, is_active, created_at, updated_at
            FROM dbe_entities;
            DROP TABLE dbe_entities;
            ALTER TABLE dbe_entities_new RENAME TO dbe_entities;
            CREATE INDEX IF NOT EXISTS idx_dbe_entities_code ON dbe_entities(entity_code);
            CREATE INDEX IF NOT EXISTS idx_dbe_entities_type ON dbe_entities(entity_type);
            CREATE INDEX IF NOT EXISTS idx_dbe_entities_active ON dbe_entities(is_active);
            COMMIT;
            """;
        ExecuteWithForeignKeysOff(connection, script);
    }

    private static void RebuildMetrics(SqliteConnection connection)
    {
        const string script = """
            BEGIN;
            DROP VIEW IF EXISTS v_latest_metrics_snapshot;
            DROP VIEW IF EXISTS v_dated_execution_snapshot;
            DROP VIEW IF EXISTS v_observations_all;
            CREATE TABLE dbe_metrics_new (
                metric_id INTEGER PRIMARY KEY AUTOINCREMENT,
                metric_code TEXT NOT NULL UNIQUE,
                metric_name TEXT NOT NULL,
                category TEXT NOT NULL DEFAULT 'historical' CHECK (category IN ('historical', 'forecast', 'commodity', 'inventory')),
                frequency TEXT NOT NULL DEFAULT 'Annual' CHECK (frequency IN ('Annual', 'Quarterly', 'Monthly', 'Weekly', 'Daily')),
                base_unit TEXT NOT NULL,
                unit_normalization TEXT,
                description TEXT,
                is_aggregatable INTEGER NOT NULL DEFAULT 0,
                aggregation_method TEXT,
                created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
                updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
            );
            INSERT INTO dbe_metrics_new
                (metric_id, metric_code, metric_name, category, frequency, base_unit, unit_normalization, description, is_aggregatable, aggregation_method, created_at, updated_at)
            SELECT
                metric_id, metric_code, metric_name, category, frequency, base_unit, unit_normalization, description, is_aggregatable, aggregation_method, created_at, updated_at
            FROM dbe_metrics;
            DROP TABLE dbe_metrics;
            ALTER TABLE dbe_metrics_new RENAME TO dbe_metrics;
            CREATE INDEX IF NOT EXISTS idx_dbe_metrics_code ON dbe_metrics(metric_code);
            CREATE INDEX IF NOT EXISTS idx_dbe_metrics_category ON dbe_metrics(category);
            CREATE INDEX IF NOT EXISTS idx_dbe_metrics_frequency ON dbe_metrics(frequency);
            COMMIT;
            """;
        ExecuteWithForeignKeysOff(connection, script);
    }

    private static void ExecuteWithForeignKeysOff(SqliteConnection connection, string script)
    {
        using (var disable = connection.CreateCommand())
        {
            disable.CommandText = "PRAGMA foreign_keys = OFF;";
            disable.ExecuteNonQuery();
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = script;
            command.ExecuteNonQuery();
        }
        finally
        {
            using var enable = connection.CreateCommand();
            enable.CommandText = "PRAGMA foreign_keys = ON;";
            enable.ExecuteNonQuery();
        }
    }

    private static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool Verify(out string message)
    {
        if (!File.Exists(_factory.DatabasePath))
        {
            message = $"database file not found: {_factory.DatabasePath}";
            return false;
        }

        try
        {
            using var connection = _factory.OpenReadOnly();
            using var command = connection.CreateCommand();

            command.CommandText = "PRAGMA integrity_check;";
            var integrity = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);

            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name LIKE 'dbe_%';";
            var tables = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);

            message = $"integrity_check={integrity}; dbe_tables={tables}";
            return string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (SqliteException ex)
        {
            message = ex.Message;
            return false;
        }
    }
}
