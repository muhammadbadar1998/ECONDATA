using System.Globalization;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Core.Data;

/// <summary>Applies the SQLite DDL script and verifies the resulting database.</summary>
public sealed class SchemaInitializer
{
    public const int CurrentSchemaVersion = 2;

    private static readonly string[] RequiredObjects =
    {
        "dbe_schema_meta", "dbe_entities", "dbe_entity_aliases", "dbe_metrics", "dbe_metric_synonyms",
        "dbe_sources", "dbe_entity_membership", "dbe_observations", "dbe_pipeline_runs", "dbe_embeddings",
        "dbe_derived_observations", "v_observations_all", "v_latest_metrics_snapshot", "v_dated_execution_snapshot",
    };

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
            Migrate(connection);
            using var command = connection.CreateCommand();
            command.CommandText = script;
            command.ExecuteNonQuery();
            _logger.Info("Database schema successfully initialized with dbe_* tables.");
            return true;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            _logger.Error(ex, "Failed to initialize database schema.");
            return false;
        }
    }

    /// <summary>
    /// Additive migrations. A database created before <c>dbe_schema_meta</c> is upgraded once
    /// to v2: the file is copied to <c>&lt;db&gt;.pre-v2.bak</c>, then the vocabulary CHECKs are
    /// removed from <c>dbe_entities</c>/<c>dbe_metrics</c> by create-new/copy/drop/rename in a
    /// transaction, preserving ids and rows. Vocabulary now lives in the JSON catalogs.
    /// </summary>
    private void Migrate(SqliteConnection connection)
    {
        if (TableExists(connection, "dbe_pipeline_runs")
            && !HasColumn(connection, "dbe_pipeline_runs", "tiers_written"))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE dbe_pipeline_runs ADD COLUMN tiers_written TEXT;";
            command.ExecuteNonQuery();
        }

        if (!TableExists(connection, "dbe_entities")
            || (TableExists(connection, "dbe_schema_meta") && ReadVersion(connection) >= CurrentSchemaVersion))
        {
            return;
        }

        var backupPath = _factory.DatabasePath + ".pre-v2.bak";
        Backup(connection, backupPath);
        _logger.Info("Migrating database to schema v2; backup written to {Path}.", backupPath);

        RebuildWithoutVocabularyCheck(connection);
        WriteVersion(connection, CurrentSchemaVersion);
        _logger.Info("Schema migration to v{Version} complete.", CurrentSchemaVersion);
    }

    private static void Backup(SqliteConnection connection, string backupPath)
    {
        using var destination = new SqliteConnection($"Data Source={backupPath}");
        destination.Open();
        connection.BackupDatabase(destination);
    }

    private static void RebuildWithoutVocabularyCheck(SqliteConnection connection)
    {
        var statements = new[]
        {
            "DROP VIEW IF EXISTS v_latest_metrics_snapshot;",
            "DROP VIEW IF EXISTS v_dated_execution_snapshot;",
            "DROP VIEW IF EXISTS v_observations_all;",
            """
            CREATE TABLE dbe_entities_new (
                entity_id INTEGER PRIMARY KEY AUTOINCREMENT,
                entity_code TEXT NOT NULL UNIQUE,
                entity_name TEXT NOT NULL,
                entity_type TEXT NOT NULL DEFAULT 'country',
                is_aggregate INTEGER NOT NULL DEFAULT 0,
                parent_entity_id INTEGER REFERENCES dbe_entities(entity_id) ON DELETE SET NULL,
                is_latest INTEGER NOT NULL DEFAULT 1,
                is_active INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
                updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
            );
            """,
            """
            INSERT INTO dbe_entities_new
                (entity_id, entity_code, entity_name, entity_type, is_aggregate, parent_entity_id, is_latest, is_active, created_at, updated_at)
            SELECT
                entity_id, entity_code, entity_name, entity_type, is_aggregate, parent_entity_id, is_latest, is_active, created_at, updated_at
            FROM dbe_entities;
            """,
            "DROP TABLE dbe_entities;",
            "ALTER TABLE dbe_entities_new RENAME TO dbe_entities;",
            "CREATE INDEX IF NOT EXISTS idx_dbe_entities_code ON dbe_entities(entity_code);",
            "CREATE INDEX IF NOT EXISTS idx_dbe_entities_type ON dbe_entities(entity_type);",
            "CREATE INDEX IF NOT EXISTS idx_dbe_entities_active ON dbe_entities(is_active);",
            """
            CREATE TABLE dbe_metrics_new (
                metric_id INTEGER PRIMARY KEY AUTOINCREMENT,
                metric_code TEXT NOT NULL UNIQUE,
                metric_name TEXT NOT NULL,
                category TEXT NOT NULL DEFAULT 'historical',
                frequency TEXT NOT NULL DEFAULT 'Annual',
                base_unit TEXT NOT NULL,
                unit_normalization TEXT,
                description TEXT,
                is_aggregatable INTEGER NOT NULL DEFAULT 0,
                aggregation_method TEXT,
                created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
                updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
            );
            """,
            """
            INSERT INTO dbe_metrics_new
                (metric_id, metric_code, metric_name, category, frequency, base_unit, unit_normalization, description, is_aggregatable, aggregation_method, created_at, updated_at)
            SELECT
                metric_id, metric_code, metric_name, category, frequency, base_unit, unit_normalization, description, is_aggregatable, aggregation_method, created_at, updated_at
            FROM dbe_metrics;
            """,
            "DROP TABLE dbe_metrics;",
            "ALTER TABLE dbe_metrics_new RENAME TO dbe_metrics;",
            "CREATE INDEX IF NOT EXISTS idx_dbe_metrics_code ON dbe_metrics(metric_code);",
            "CREATE INDEX IF NOT EXISTS idx_dbe_metrics_category ON dbe_metrics(category);",
            "CREATE INDEX IF NOT EXISTS idx_dbe_metrics_frequency ON dbe_metrics(frequency);",
        };

        using (var disable = connection.CreateCommand())
        {
            disable.CommandText = "PRAGMA foreign_keys = OFF;";
            disable.ExecuteNonQuery();
        }

        try
        {
            using var transaction = connection.BeginTransaction();
            foreach (var statement in statements)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = statement;
                command.ExecuteNonQuery();
            }

            using (var check = connection.CreateCommand())
            {
                check.Transaction = transaction;
                check.CommandText = "PRAGMA foreign_key_check;";
                using var reader = check.ExecuteReader();
                if (reader.Read())
                {
                    throw new InvalidOperationException("Schema migration produced foreign-key violations; rolled back.");
                }
            }

            transaction.Commit();
        }
        finally
        {
            using var enable = connection.CreateCommand();
            enable.CommandText = "PRAGMA foreign_keys = ON;";
            enable.ExecuteNonQuery();
        }
    }

    private static int ReadVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM dbe_schema_meta WHERE key = 'schema_version';";
        var value = command.ExecuteScalar() as string;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 0;
    }

    private static void WriteVersion(SqliteConnection connection, int version)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS dbe_schema_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            INSERT INTO dbe_schema_meta(key, value) VALUES ('schema_version', @version)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("@version", version.ToString(CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @table;";
        command.Parameters.AddWithValue("@table", table);
        return command.ExecuteScalar() is not null;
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

            command.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table', 'view');";
            var present = new HashSet<string>(StringComparer.Ordinal);
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    present.Add(reader.GetString(0));
                }
            }

            command.CommandText = "SELECT value FROM dbe_schema_meta WHERE key = 'schema_version';";
            var version = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);

            var missing = RequiredObjects.Where(name => !present.Contains(name)).ToList();
            var versionOk = string.Equals(version, CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            message = $"integrity_check={integrity}; schema_version={version}; missing={(missing.Count == 0 ? "none" : string.Join(",", missing))}";
            return string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase) && versionOk && missing.Count == 0;
        }
        catch (SqliteException ex)
        {
            message = ex.Message;
            return false;
        }
    }
}
