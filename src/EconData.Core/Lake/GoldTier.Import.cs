using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using EconData.Core.Analytics;
using EconData.Core.Data;
using Microsoft.Data.Sqlite;
using Serilog;

namespace EconData.Core.Lake;

public sealed partial class GoldTier
{
    /// <summary>
    /// One-way migration from SQLite. The import is built into a staging DuckDB file and
    /// only swapped in when every imported table matches on natural keys, so a failed or
    /// partial import can never become the serving database.
    /// </summary>
    public ImportSummary ImportFromSqlite(SqliteConnectionFactory sqliteFactory, bool dryRun = false)
    {
        ArgumentNullException.ThrowIfNull(sqliteFactory);

        using var source = sqliteFactory.OpenReadOnly();
        if (dryRun)
        {
            return BuildImportSummary(source, dryRun: true);
        }

        var stagePath = Path.Combine(
            Path.GetDirectoryName(_dbPath)!,
            $".econdata-import-{Guid.NewGuid():N}.duckdb");
        var stage = new GoldTier(stagePath, _schemaPath, _logger);
        try
        {
            stage.EnsureSchema();
            stage.ImportAll(source);
            var summary = stage.BuildImportSummary(source, dryRun: false);
            if (!summary.IsMatch)
            {
                _logger.Error(
                    "Import validation failed; the live gold file was not replaced. {Count} natural-key mismatch(es).",
                    summary.MismatchKeys.Count);
                return summary;
            }

            File.Move(stagePath, _dbPath, overwrite: true);
            DeleteFileIfExists(_dbPath + ".wal");
            _logger.Information(
                "Import from SQLite complete: {MetricCount} metrics, {ObservationCount} observations, {DerivedCount} derived rows.",
                summary.MetricsGold,
                summary.ObservationsGold,
                summary.DerivedGold);
            return summary;
        }
        finally
        {
            DeleteFileIfExists(stagePath);
            DeleteFileIfExists(stagePath + ".wal");
        }
    }

    private void ImportAll(SqliteConnection source)
    {
        ImportEntities(source);
        var metrics = ImportMetrics(source);
        ImportAliases(source);
        ImportSynonyms(source, metrics);
        var entityIds = LoadEntityCodeToId();
        var metricIds = LoadMetricCodeToId();
        ImportSources(source, ReadIdMap(source, "SELECT metric_id, metric_code FROM dbe_metrics"), metricIds);
        var sourceIds = LoadSourceKeyToId();
        ImportMemberships(source, entityIds);
        ImportObservations(
            source,
            ReadIdMap(source, "SELECT metric_id, metric_code FROM dbe_metrics"),
            metricIds,
            ReadIdMap(source, "SELECT entity_id, entity_code FROM dbe_entities"),
            entityIds,
            ReadSourceKeyMap(source),
            sourceIds);
        ImportDerived(source, metricIds, entityIds);
        ImportRuns(source);
    }

    private ImportSummary BuildImportSummary(SqliteConnection source, bool dryRun)
    {
        var summary = new ImportSummary(
            (int)CountSqlite(source, "dbe_entities"),
            Exists ? (int)CountGold("dbe_entities") : 0,
            (int)CountSqlite(source, "dbe_metrics"),
            Exists ? (int)CountGold("dbe_metrics") : 0,
            (int)CountSqlite(source, "dbe_sources"),
            Exists ? (int)CountGold("dbe_sources") : 0,
            (int)CountSqlite(source, "dbe_observations"),
            Exists ? (int)CountGold("dbe_observations") : 0,
            dryRun ? Array.Empty<string>() : Mismatches(source),
            DryRun: dryRun)
        {
            AliasesSource = (int)CountSqlite(source, "dbe_entity_aliases"),
            AliasesGold = Exists ? (int)CountGold("dbe_entity_aliases") : 0,
            MembershipsSource = (int)CountSqlite(source, "dbe_entity_membership"),
            MembershipsGold = Exists ? (int)CountGold("dbe_entity_membership") : 0,
            SynonymsSource = (int)CountSqlite(source, "dbe_metric_synonyms"),
            SynonymsGold = Exists ? (int)CountGold("dbe_metric_synonyms") : 0,
            DerivedSource = (int)CountSqlite(source, "dbe_derived_observations"),
            DerivedGold = Exists ? (int)CountGold("dbe_derived_observations") : 0,
            RunsSource = (int)CountSqlite(source, "dbe_pipeline_runs"),
            RunsGold = Exists ? (int)CountGold("dbe_pipeline_runs") : 0,
        };
        return summary;
    }

    private void ImportAliases(SqliteConnection source)
    {
        var entityIds = LoadEntityCodeToId();
        using var command = source.CreateCommand();
        command.CommandText =
            "SELECT e.entity_code, a.provider, a.provider_code " +
            "FROM dbe_entity_aliases a JOIN dbe_entities e ON e.entity_id = a.entity_id";
        using var reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            if (!entityIds.TryGetValue(reader.GetString(0), out var entityId)) continue;
            rows.Add(new object?[] { entityId, reader.GetString(1), reader.GetString(2) });
        }

        Upsert(
            "dbe_entity_aliases",
            new[] { "entity_id", "provider", "provider_code" },
            rows,
            new[] { "provider", "provider_code" },
            new[] { "entity_id" });
    }

    private void ImportSynonyms(SqliteConnection source, IReadOnlyDictionary<string, int> metricIds)
    {
        using var command = source.CreateCommand();
        command.CommandText =
            "SELECT m.metric_code, s.synonym " +
            "FROM dbe_metric_synonyms s JOIN dbe_metrics m ON m.metric_id = s.metric_id";
        using var reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            if (!metricIds.TryGetValue(reader.GetString(0), out var metricId)) continue;
            rows.Add(new object?[] { metricId, reader.GetString(1) });
        }

        Upsert(
            "dbe_metric_synonyms",
            new[] { "metric_id", "synonym" },
            rows,
            new[] { "metric_id", "synonym" },
            Array.Empty<string>());
    }

    private void ImportMemberships(SqliteConnection source, IReadOnlyDictionary<string, int> entityIds)
    {
        using var command = source.CreateCommand();
        command.CommandText =
            "SELECT a.entity_code, m.entity_code, x.start_date, x.end_date " +
            "FROM dbe_entity_membership x " +
            "JOIN dbe_entities a ON a.entity_id = x.aggregate_entity_id " +
            "JOIN dbe_entities m ON m.entity_id = x.member_entity_id";
        using var reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            if (!entityIds.TryGetValue(reader.GetString(0), out var aggregateId)) continue;
            if (!entityIds.TryGetValue(reader.GetString(1), out var memberId)) continue;
            rows.Add(new object?[]
            {
                aggregateId,
                memberId,
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
            });
        }

        Upsert(
            "dbe_entity_membership",
            new[] { "aggregate_entity_id", "member_entity_id", "start_date", "end_date" },
            rows,
            new[] { "aggregate_entity_id", "member_entity_id", "start_date" },
            new[] { "end_date" });
    }

    private void ImportDerived(
        SqliteConnection source,
        IReadOnlyDictionary<string, int> metricIds,
        IReadOnlyDictionary<string, int> entityIds)
    {
        using var command = source.CreateCommand();
        command.CommandText =
            "SELECT m.metric_code, e.entity_code, d.start_date, d.end_date, d.val, d.unit, " +
            "d.aggregation_method, d.member_count, d.covered_count, d.computed_at " +
            "FROM dbe_derived_observations d " +
            "JOIN dbe_metrics m ON m.metric_id = d.metric_id " +
            "JOIN dbe_entities e ON e.entity_id = d.entity_id";
        using var reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            if (!metricIds.TryGetValue(reader.GetString(0), out var metricId)) continue;
            if (!entityIds.TryGetValue(reader.GetString(1), out var entityId)) continue;
            rows.Add(new object?[]
            {
                metricId,
                entityId,
                reader.GetString(2),
                reader.GetString(3),
                reader.GetDouble(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.GetString(9),
            });
        }

        Upsert(
            "dbe_derived_observations",
            new[]
            {
                "metric_id", "entity_id", "start_date", "end_date", "val", "unit",
                "aggregation_method", "member_count", "covered_count", "computed_at",
            },
            rows,
            new[] { "metric_id", "entity_id", "start_date", "end_date" },
            new[] { "val", "unit", "aggregation_method", "member_count", "covered_count", "computed_at" });
    }

    private void ImportRuns(SqliteConnection source)
    {
        var existing = Keys(
            "SELECT run_timestamp || '\u001f' || COALESCE(dag_id, '') || '\u001f' || " +
            "COALESCE(task_id, '') || '\u001f' || status FROM dbe_pipeline_runs");

        using var command = source.CreateCommand();
        command.CommandText =
            "SELECT run_timestamp, dag_id, task_id, metrics_extracted, observations_upserted, " +
            "observations_skipped, providers, source_ids, status, execution_seconds, tiers_written " +
            "FROM dbe_pipeline_runs";
        using var reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var dag = reader.IsDBNull(1) ? null : reader.GetString(1);
            var task = reader.IsDBNull(2) ? null : reader.GetString(2);
            var key = $"{reader.GetString(0)}\u001f{dag}\u001f{task}\u001f{reader.GetString(8)}";
            if (!existing.Add(key)) continue;
            rows.Add(new object?[]
            {
                reader.GetString(0),
                dag,
                task,
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8),
                reader.GetDouble(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
            });
        }

        Insert(
            "dbe_pipeline_runs",
            new[]
            {
                "run_timestamp", "dag_id", "task_id", "metrics_extracted", "observations_upserted",
                "observations_skipped", "providers", "source_ids", "status", "execution_seconds",
                "tiers_written",
            },
            rows);
    }

    private void Insert(string table, string[] columns, IReadOnlyList<object?[]> rows)
    {
        if (rows.Count == 0) return;

        var header = $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ";
        var chunkSize = Math.Max(1, MaxParametersPerStatement / columns.Length);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        for (var offset = 0; offset < rows.Count; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, rows.Count - offset);
            var sql = new StringBuilder(header);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            for (var i = 0; i < count; i++)
            {
                if (i > 0) sql.Append(", ");
                sql.Append('(');
                for (var c = 0; c < columns.Length; c++)
                {
                    if (c > 0) sql.Append(", ");
                    sql.Append('?');
                    Bind(command, rows[offset + i][c]);
                }

                sql.Append(')');
            }

            sql.Append(';');
            command.CommandText = sql.ToString();
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static long CountSqlite(SqliteConnection source, string table)
    {
        using var command = source.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
