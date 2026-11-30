using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using EconData.Core.Entities;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Core.Data;

/// <summary>
/// Loads the normalized dbe_* tables into SQLite. Faithful port of the former
/// PostgreSQL loader: idempotent UPSERTs, self-seeding entities, and an audit log.
/// </summary>
public sealed class DatabaseLoader
{
    // SQLite caps bound parameters per statement (32766 in modern builds here);
    // stay well under it by splitting large UPSERTs into chunks.

    private readonly SqliteConnectionFactory _factory;
    private readonly SchemaInitializer _schema;
    private readonly string _schemaScriptPath;
    private readonly ILogger _logger;

    public DatabaseLoader(SqliteConnectionFactory factory, string schemaScriptPath, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaScriptPath);
        ArgumentNullException.ThrowIfNull(logger);
        _factory = factory;
        _schemaScriptPath = schemaScriptPath;
        _logger = logger;
        _schema = new SchemaInitializer(factory, logger);
    }

    public bool VerifyOrInitSchema() => _schema.Initialize(_schemaScriptPath);

    public bool CheckSchema(out string message) => _schema.Verify(out message);

    // ---- Entities / aliases ----
    public void SeedEntities(IReadOnlyList<EntitySeedRow> entities, IReadOnlyList<EntitySeedAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(aliases);

        var entityRows = RegistryRows.Entities(entities);
        WriteRows(
            "dbe_entities",
            new[] { "entity_code", "entity_name", "entity_type", "is_aggregate" },
            entityRows,
            new[] { "entity_code" },
            new[] { "entity_name", "entity_type", "is_aggregate" });

        var parents = entities.Where(e => !string.IsNullOrEmpty(e.ParentEntityCode)).ToList();
        if (parents.Count > 0)
        {
            using var connection = _factory.Open();
            using var transaction = connection.BeginTransaction();
            foreach (var entity in parents)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    "UPDATE dbe_entities SET parent_entity_id = " +
                    "(SELECT entity_id FROM dbe_entities WHERE entity_code = @parent) WHERE entity_code = @child";
                command.Parameters.AddWithValue("@parent", entity.ParentEntityCode);
                command.Parameters.AddWithValue("@child", entity.EntityCode);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        var codeToId = CodeMap.Entities(_factory.Open);

        var aliasRows = RegistryRows.Aliases(aliases, codeToId);
        using (var connection = _factory.Open())
        using (var transaction = connection.BeginTransaction())
        {
            BulkUpsert.Execute(
                connection,
                transaction,
                "dbe_entity_aliases",
                new[] { "entity_id", "provider", "provider_code" },
                aliasRows,
                new[] { "provider", "provider_code" },
                new[] { "entity_id" },
                BulkWriteDialect.SqliteNamed);
            ReconcileAliases(connection, transaction, aliases);
            transaction.Commit();
        }

        _logger.Info("Seeded {Entities} entities and {Aliases} aliases.", entities.Count, aliasRows.Count);
    }

    public void SeedMemberships(IReadOnlyDictionary<string, IReadOnlyList<string>> memberships)
    {
        ArgumentNullException.ThrowIfNull(memberships);

        var codeToId = CodeMap.Entities(_factory.Open);
        var rows = RegistryRows.Memberships(memberships, codeToId);

        using (var connection = _factory.Open())
        using (var transaction = connection.BeginTransaction())
        {
            BulkUpsert.Execute(
                connection,
                transaction,
                "dbe_entity_membership",
                new[] { "aggregate_entity_id", "member_entity_id", "start_date" },
                rows,
                new[] { "aggregate_entity_id", "member_entity_id", "start_date" },
                Array.Empty<string>(),
                BulkWriteDialect.SqliteNamed);
            ReconcileMemberships(connection, transaction, rows);
            transaction.Commit();
        }

        _logger.Info("Seeded {Count} aggregate memberships.", rows.Count);
    }

    // ---- Metrics + synonyms + sources ----
    public void UpsertMetrics(IReadOnlyList<MetricRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        var metricRows = RegistryRows.Metrics(records);
        WriteRows(
            "dbe_metrics",
            new[] { "metric_code", "metric_name", "category", "frequency", "base_unit", "unit_normalization", "description", "is_aggregatable", "aggregation_method" },
            metricRows,
            new[] { "metric_code" },
            new[] { "metric_name", "category", "frequency", "base_unit", "unit_normalization", "description", "is_aggregatable", "aggregation_method" });

        var codeToId = CodeMap.Metrics(_factory.Open);

        var synonymRows = RegistryRows.MetricSynonyms(records, codeToId);

        using (var connection = _factory.Open())
        using (var transaction = connection.BeginTransaction())
        {
            BulkUpsert.Execute(
                connection,
                transaction,
                "dbe_metric_synonyms",
                new[] { "metric_id", "synonym" },
                synonymRows,
                new[] { "metric_id", "synonym" },
                Array.Empty<string>(),
                BulkWriteDialect.SqliteNamed);
            ReconcileSynonyms(connection, transaction, synonymRows);
            transaction.Commit();
        }

        _logger.Info("Upserted {Metrics} metrics and {Synonyms} synonyms.", records.Count, synonymRows.Count);
    }

    public void UpsertSources(IReadOnlyList<MetricRecord> records, IReadOnlyDictionary<string, int> metricIdByCode)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(metricIdByCode);

        var rows = RegistryRows.Sources(records, metricIdByCode);

        WriteRows(
            "dbe_sources",
            new[] { "provider", "dataset", "indicator_code", "metric_id", "dimension_key", "entity_scope" },
            rows,
            new[] { "provider", "dataset", "indicator_code" },
            new[] { "metric_id", "dimension_key", "entity_scope" });
        _logger.Info("Upserted {Count} sources.", rows.Count);
    }

    public (IReadOnlyDictionary<string, int> MetricIds, IReadOnlyDictionary<string, int> SourceIds) GetMetricAndSourceIds()
    {
        var metricIds = CodeMap.Metrics(_factory.Open);

        var sourceIds = new Dictionary<string, int>(StringComparer.Ordinal);
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT s.source_id, m.metric_code FROM dbe_sources s JOIN dbe_metrics m ON m.metric_id = s.metric_id";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            sourceIds[reader.GetString(1)] = reader.GetInt32(0);
        }

        _logger.Debug("Resolved {Metrics} metric ids and {Sources} source ids.", metricIds.Count, sourceIds.Count);
        return (metricIds, sourceIds);
    }

    // ---- Observations ----
    public int UpsertObservations(string metricCode, IReadOnlyList<ObservationRecord> observations, int metricId, int sourceId)
    {
        ArgumentNullException.ThrowIfNull(observations);
        if (observations.Count == 0)
        {
            return 0;
        }

        using var connection = _factory.Open();
        using var transaction = connection.BeginTransaction();
        var codeToId = CodeMap.Entities(connection);

        // Auto-register entities not yet present (self-seeding universe).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<object?[]>();
        foreach (var observation in observations)
        {
            if (!codeToId.ContainsKey(observation.EntityCode) && seen.Add(observation.EntityCode))
            {
                missing.Add(new object?[]
                {
                    observation.EntityCode,
                    string.IsNullOrEmpty(observation.EntityName) ? observation.EntityCode : observation.EntityName,
                    "country",
                    false,
                });
            }
        }

        if (missing.Count > 0)
        {
            WriteRows(
                connection,
                transaction,
                "dbe_entities",
                new[] { "entity_code", "entity_name", "entity_type", "is_aggregate" },
                missing,
                new[] { "entity_code" },
                new[] { "entity_name", "entity_type", "is_aggregate" });
            codeToId = CodeMap.Entities(connection);
            _logger.Info("Auto-registered {Count} new entities for '{Metric}'.", missing.Count, metricCode);
        }

        var finalRows = new List<object?[]>();
        foreach (var observation in observations)
        {
            finalRows.Add(new object?[]
            {
                metricId,
                codeToId[observation.EntityCode],
                sourceId,
                FormatDate(observation.StartDate),
                FormatDate(observation.EndDate),
                observation.Val,
                observation.RawVal,
                observation.Unit,
                observation.PeriodStr,
                FormatTimestamp(observation.ExtractedAt),
            });
        }

        WriteRows(
            connection,
            transaction,
            "dbe_observations",
            new[] { "metric_id", "entity_id", "source_id", "start_date", "end_date", "val", "raw_val", "unit", "period_str", "extracted_at" },
            finalRows,
            new[] { "metric_id", "entity_id", "start_date", "end_date" },
            new[] { "val", "raw_val", "unit", "period_str", "extracted_at" });

        transaction.Commit();
        _logger.Info("Upserted {Count} observations for '{Metric}'.", finalRows.Count, metricCode);
        return finalRows.Count;
    }

    public int UpsertDerivedObservations(int metricId, IReadOnlyList<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return 0;
        }

        return WriteRows(
            "dbe_derived_observations",
            new[] { "metric_id", "entity_id", "start_date", "end_date", "val", "unit", "aggregation_method", "member_count", "covered_count" },
            rows.Select(r => new object?[] { metricId, r[0], r[1], r[2], r[3], r[4], r[5], r[6], r[7] }).ToList(),
            new[] { "metric_id", "entity_id", "start_date", "end_date" },
            new[] { "val", "unit", "aggregation_method", "member_count", "covered_count", "computed_at" });
    }

    // ---- Audit ----
    public void LogPipelineRun(
        string dagId,
        string taskId,
        int metricsExtracted,
        int observationsUpserted,
        int observationsSkipped,
        IReadOnlyList<string> providers,
        IReadOnlyList<int> sourceIds,
        string status,
        double executionSeconds,
        string? tiersWritten = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(sourceIds);

        try
        {
            using var connection = _factory.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO dbe_pipeline_runs (dag_id, task_id, metrics_extracted, observations_upserted, observations_skipped, providers, source_ids, status, execution_seconds, tiers_written) " +
                "VALUES (@dag, @task, @metrics, @upserted, @skipped, @providers, @sources, @status, @seconds, @tiers)";
            command.Parameters.AddWithValue("@dag", dagId);
            command.Parameters.AddWithValue("@task", taskId);
            command.Parameters.AddWithValue("@metrics", metricsExtracted);
            command.Parameters.AddWithValue("@upserted", observationsUpserted);
            command.Parameters.AddWithValue("@skipped", observationsSkipped);
            command.Parameters.AddWithValue("@providers", JsonSerializer.Serialize(providers));
            command.Parameters.AddWithValue("@sources", JsonSerializer.Serialize(sourceIds));
            command.Parameters.AddWithValue("@status", status);
            command.Parameters.AddWithValue("@seconds", executionSeconds);
            command.Parameters.AddWithValue("@tiers", (object?)tiersWritten ?? DBNull.Value);
            command.ExecuteNonQuery();
            _logger.Info("Pipeline run audit logged into dbe_pipeline_runs.");
        }
        catch (SqliteException ex)
        {
            _logger.Error(ex, "Failed to log pipeline run.");
        }
    }

    // ---- Internals ----
    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatTimestamp(DateTimeOffset value)
        => value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private int WriteRows(
        string table,
        string[] columns,
        IReadOnlyList<object?[]> rows,
        string[] conflictColumns,
        string[] updateColumns)
        => BulkUpsert.Execute(
            _factory.Open,
            table,
            columns,
            rows,
            conflictColumns,
            updateColumns,
            BulkWriteDialect.SqliteNamed,
            _logger);

    private static int WriteRows(
        DbConnection connection,
        DbTransaction transaction,
        string table,
        string[] columns,
        IReadOnlyList<object?[]> rows,
        string[] conflictColumns,
        string[] updateColumns)
        => BulkUpsert.Execute(
            connection,
            transaction,
            table,
            columns,
            rows,
            conflictColumns,
            updateColumns,
            BulkWriteDialect.SqliteNamed);

    private static void ReconcileAliases(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<EntitySeedAlias> aliases)
    {
        var keep = aliases
            .Select(alias => (alias.Provider, alias.ProviderCode))
            .ToHashSet();
        var stale = new List<(string Provider, string ProviderCode)>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT provider, provider_code FROM dbe_entity_aliases;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var key = (reader.GetString(0), reader.GetString(1));
                if (!keep.Contains(key))
                {
                    stale.Add(key);
                }
            }
        }

        ReconcileRows(connection, transaction, "DELETE FROM dbe_entity_aliases WHERE provider = @p0 AND provider_code = @p1",
            stale.Select(key => new object?[] { key.Provider, key.ProviderCode }).ToList());
    }

    private static void ReconcileMemberships(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<object?[]> rows)
    {
        var keep = rows
            .Select(row => (
                Convert.ToInt32(row[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(row[1], CultureInfo.InvariantCulture),
                Convert.ToString(row[2], CultureInfo.InvariantCulture) ?? string.Empty))
            .ToHashSet();
        var stale = new List<(int Aggregate, int Member, string Start)>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT aggregate_entity_id, member_entity_id, start_date FROM dbe_entity_membership;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var key = (reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2));
                if (!keep.Contains(key))
                {
                    stale.Add(key);
                }
            }
        }

        ReconcileRows(connection, transaction,
            "DELETE FROM dbe_entity_membership WHERE aggregate_entity_id = @p0 AND member_entity_id = @p1 AND start_date = @p2",
            stale.Select(key => new object?[] { key.Aggregate, key.Member, key.Start }).ToList());
    }

    private static void ReconcileSynonyms(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<object?[]> rows)
    {
        var keep = rows
            .Select(row => (
                Convert.ToInt32(row[0], CultureInfo.InvariantCulture),
                Convert.ToString(row[1], CultureInfo.InvariantCulture) ?? string.Empty))
            .ToHashSet();
        var stale = new List<(int MetricId, string Synonym)>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT metric_id, synonym FROM dbe_metric_synonyms;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var key = (reader.GetInt32(0), reader.GetString(1));
                if (!keep.Contains(key))
                {
                    stale.Add(key);
                }
            }
        }

        ReconcileRows(connection, transaction,
            "DELETE FROM dbe_metric_synonyms WHERE metric_id = @p0 AND synonym = @p1",
            stale.Select(key => new object?[] { key.MetricId, key.Synonym }).ToList());
    }

    private static void ReconcileRows(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        IReadOnlyList<object?[]> keys)
    {
        foreach (var key in keys)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            for (var i = 0; i < key.Length; i++)
            {
                command.Parameters.AddWithValue($"@p{i}", key[i] ?? DBNull.Value);
            }

            command.ExecuteNonQuery();
        }
    }
}
