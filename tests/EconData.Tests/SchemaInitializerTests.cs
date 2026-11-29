using EconData.Core.Data;
using Microsoft.Data.Sqlite;
using Serilog;

namespace EconData.Tests;

public class SchemaInitializerTests : IDisposable
{
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly ILogger _logger = new LoggerConfiguration().CreateLogger();

    public SchemaInitializerTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "econdata-schema-init-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new SqliteConnectionFactory(_dbPath);
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        SqliteConnection.ClearAllPools();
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
}
