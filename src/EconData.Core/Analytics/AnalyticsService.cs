using System.Globalization;
using EconData.Core.Data;

namespace EconData.Core.Analytics;

/// <summary>
/// Read-only analytics over the normalized <c>dbe_*</c> tables, backing the web
/// dashboard's JSON endpoints. SQLite (<c>output/econdata.db</c>) is the single
/// structured serving store.
/// </summary>
public sealed class AnalyticsService
{
    private readonly SqliteConnectionFactory _factory;

    public AnalyticsService(SqliteConnectionFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    private Microsoft.Data.Sqlite.SqliteConnection Open() => _factory.OpenReadOnly();

    public OverviewStats GetOverview()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT
                (SELECT COUNT(*) FROM dbe_entities),
                (SELECT COUNT(*) FROM dbe_entity_aliases),
                (SELECT COUNT(*) FROM dbe_metrics),
                (SELECT COUNT(*) FROM dbe_sources),
                (SELECT COUNT(*) FROM dbe_observations),
                (SELECT COUNT(*) FROM dbe_embeddings),
                (SELECT COUNT(*) FROM dbe_entity_membership),
                (SELECT status FROM dbe_pipeline_runs ORDER BY run_id DESC LIMIT 1),
                (SELECT run_timestamp FROM dbe_pipeline_runs ORDER BY run_id DESC LIMIT 1)
            """;

        using var reader = command.ExecuteReader();
        reader.Read();
        return new OverviewStats(
            EntityCount: Int(reader, 0),
            AliasCount: Int(reader, 1),
            MetricCount: Int(reader, 2),
            SourceCount: Int(reader, 3),
            ObservationCount: Long(reader, 4),
            EmbeddingCount: Int(reader, 5),
            MembershipCount: Int(reader, 6),
            LastRunStatus: reader.IsDBNull(7) ? null : reader.GetString(7),
            LastRunTimestamp: reader.IsDBNull(8) ? null : reader.GetString(8));
    }

    public IReadOnlyList<MetricCoverage> GetMetricCoverage()
    {
        using var connection = Open();
        // Pre-aggregate raw and derived counts once per metric instead of running two
        // correlated subqueries over dbe_derived_observations for every metric.
        const string sql = """
            WITH raw AS (
                SELECT metric_id,
                       COUNT(DISTINCT entity_id) AS entity_count,
                       COUNT(*) AS observation_count,
                       MIN(start_date) AS min_period,
                       MAX(start_date) AS max_period
                FROM dbe_observations
                GROUP BY metric_id
            ),
            derived AS (
                SELECT metric_id,
                       COUNT(DISTINCT entity_id) AS derived_entity_count,
                       COUNT(*) AS derived_observation_count
                FROM dbe_derived_observations
                GROUP BY metric_id
            )
            SELECT
                m.metric_code,
                m.metric_name,
                m.category,
                m.frequency,
                m.base_unit,
                COALESCE(r.entity_count, 0) AS entity_count,
                COALESCE(r.observation_count, 0) AS observation_count,
                COALESCE(d.derived_entity_count, 0) AS derived_entity_count,
                COALESCE(d.derived_observation_count, 0) AS derived_observation_count,
                r.min_period,
                r.max_period
            FROM dbe_metrics m
            LEFT JOIN raw r ON r.metric_id = m.metric_id
            LEFT JOIN derived d ON d.metric_id = m.metric_id
            ORDER BY m.metric_code;
            """;

        var list = new List<MetricCoverage>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new MetricCoverage(
                MetricCode: reader.GetString(0),
                MetricName: reader.GetString(1),
                Category: reader.GetString(2),
                Frequency: reader.GetString(3),
                BaseUnit: reader.GetString(4),
                EntityCount: Int(reader, 5),
                ObservationCount: Int(reader, 6),
                DerivedEntityCount: reader.IsDBNull(7) ? 0 : Int(reader, 7),
                DerivedObservationCount: reader.IsDBNull(8) ? 0 : Int(reader, 8),
                MinPeriod: reader.IsDBNull(9) ? null : reader.GetString(9),
                MaxPeriod: reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return list;
    }

    public IReadOnlyList<SeriesPoint> GetSeries(string entity, string metric)
    {
        using var connection = Open();
        const string sql = """
            SELECT e.entity_code, m.metric_code, o.start_date, o.val, o.unit, o.period_str, o.source_kind
            FROM v_observations_all o
            JOIN dbe_entities e ON o.entity_id = e.entity_id
            JOIN dbe_metrics m ON o.metric_id = m.metric_id
            WHERE e.entity_code = @entity AND m.metric_code = @metric
            ORDER BY o.start_date, o.source_kind, o.end_date, o.id;
            """;

        var list = new List<SeriesPoint>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@entity", entity);
        command.Parameters.AddWithValue("@metric", metric);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Series(reader, withSourceKind: true));
        }

        return list;
    }

    public IReadOnlyList<SeriesPoint> GetSeriesForEntities(string metric, IReadOnlyList<string> entities)
    {
        var list = new List<SeriesPoint>();
        if (entities.Count == 0)
        {
            return list;
        }

        using var connection = Open();
        var names = string.Join(", ", entities.Select((_, i) => $"@entity{i}"));
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT e.entity_code, m.metric_code, o.start_date, o.val, o.unit, o.period_str, o.source_kind
            FROM v_observations_all o
            JOIN dbe_entities e ON o.entity_id = e.entity_id
            JOIN dbe_metrics m ON o.metric_id = m.metric_id
            WHERE m.metric_code = @metric AND e.entity_code IN ({names})
            ORDER BY e.entity_code, o.start_date, o.source_kind, o.end_date, o.id;
            """;
        command.Parameters.AddWithValue("@metric", metric);
        for (var i = 0; i < entities.Count; i++)
        {
            command.Parameters.AddWithValue($"@entity{i}", entities[i]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Series(reader, withSourceKind: true));
        }

        return list;
    }

    public IReadOnlyList<LatestSnapshotRow> GetLatestSnapshot(string? entity, string? metric, string? category, int limit)
    {
        limit = Math.Clamp(limit, 1, AnalyticsLimits.MaxRows);
        using var connection = Open();
        var filtered = !string.IsNullOrEmpty(entity) || !string.IsNullOrEmpty(metric);
        var sql = filtered
            ? AnalyticsQueries.LatestSeries(AnalyticsQueries.SnapshotPredicate(entity, metric, category)) +
              " ORDER BY country_code, metric_code LIMIT @limit;"
            : UnfilteredLatestSnapshotSql(category);

        var list = new List<LatestSnapshotRow>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (!string.IsNullOrEmpty(entity))
        {
            command.Parameters.AddWithValue("@entity", entity);
        }

        if (!string.IsNullOrEmpty(metric))
        {
            command.Parameters.AddWithValue("@metric", metric);
        }

        if (!string.IsNullOrEmpty(category))
        {
            command.Parameters.AddWithValue("@category", category);
        }

        command.Parameters.AddWithValue("@limit", limit);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Snapshot(reader));
        }

        return list;
    }

    // Filtered reads only need the latest row for the requested entity/metric, so rank the
    // matching rows directly instead of materialising the global latest-per-series view.
    internal static string UnfilteredLatestSnapshotSql(string? category)
    {
        var categoryFilter = string.IsNullOrEmpty(category) ? string.Empty : " AND m.category = @category";
        return $"""
            WITH limited AS (
                SELECT e.entity_id, e.entity_code AS country_code, e.entity_name AS country_name,
                       m.metric_id, m.metric_code, m.metric_name, m.category, m.frequency, m.base_unit
                FROM dbe_entities e
                CROSS JOIN dbe_metrics m
                WHERE e.is_active = 1{categoryFilter}
                  AND (EXISTS (
                        SELECT 1 FROM dbe_observations o
                        WHERE o.metric_id = m.metric_id AND o.entity_id = e.entity_id)
                    OR EXISTS (
                        SELECT 1 FROM dbe_derived_observations d
                        WHERE d.metric_id = m.metric_id AND d.entity_id = e.entity_id))
                ORDER BY e.entity_code, m.metric_code
                LIMIT @limit
            ),
            candidates AS (
                SELECT l.entity_id, l.metric_id, l.country_code, l.country_name, l.metric_code,
                       l.metric_name, l.category, l.frequency, l.base_unit,
                       o.val, o.start_date, o.end_date, 0 AS kind, o.id
                FROM limited l
                JOIN dbe_observations o ON o.metric_id = l.metric_id AND o.entity_id = l.entity_id
                UNION ALL
                SELECT l.entity_id, l.metric_id, l.country_code, l.country_name, l.metric_code,
                       l.metric_name, l.category, l.frequency, l.base_unit,
                       d.val, d.start_date, d.end_date, 1 AS kind, d.id
                FROM limited l
                JOIN dbe_derived_observations d ON d.metric_id = l.metric_id AND d.entity_id = l.entity_id
            ),
            ranked AS (
                SELECT country_code, country_name, metric_code, metric_name, category, frequency,
                       base_unit, val AS value, start_date AS period,
                       CASE WHEN kind = 0 THEN 'raw' ELSE 'derived' END AS source_kind,
                       ROW_NUMBER() OVER (
                           PARTITION BY metric_id, entity_id
                           ORDER BY start_date DESC, end_date DESC, kind, id DESC) AS rank_no
                FROM candidates
            )
            SELECT country_code, country_name, metric_code, metric_name, category, frequency,
                   base_unit, value, period, source_kind
            FROM ranked
            WHERE rank_no = 1
            ORDER BY country_code, metric_code
            LIMIT @limit;
            """;
    }

    public IReadOnlyList<LatestSnapshotRow> RankEntities(string metric, string direction, int limit)
    {
        limit = Math.Clamp(limit, 1, AnalyticsLimits.MaxRows);
        var order = string.Equals(direction, "desc", StringComparison.OrdinalIgnoreCase) ? "DESC" : "ASC";
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = AnalyticsQueries.LatestSeries("WHERE m.metric_code = @metric") + $"""
              AND e.is_active = 1
              AND e.is_aggregate = 0
              AND e.entity_name <> e.entity_code
            ORDER BY value {order}, country_code, source_kind
            LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@metric", metric);
        command.Parameters.AddWithValue("@limit", limit);

        var list = new List<LatestSnapshotRow>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Snapshot(reader));
        }

        return list;
    }

    internal static string EntitiesSql(string? q, string? type)
    {
        var sql = new System.Text.StringBuilder("""
            WITH limited AS (
                SELECT e.entity_id, e.entity_code, e.entity_name, e.entity_type, e.is_aggregate
                FROM dbe_entities e
                WHERE e.is_active = 1
            """);

        if (!string.IsNullOrEmpty(q))
        {
            sql.Append(" AND (e.entity_code LIKE '%' || @q || '%' OR e.entity_name LIKE '%' || @q || '%')");
        }

        if (!string.IsNullOrEmpty(type))
        {
            sql.Append(" AND e.entity_type = @type");
        }

        sql.Append("""
                ORDER BY e.entity_code
                LIMIT @limit
            )
            SELECT
                l.entity_code,
                l.entity_name,
                l.entity_type,
                l.is_aggregate,
                (SELECT COUNT(*) FROM dbe_entity_aliases a WHERE a.entity_id = l.entity_id) AS alias_count,
                (SELECT COUNT(*) FROM dbe_observations o WHERE o.entity_id = l.entity_id)
                    + (SELECT COUNT(*) FROM dbe_derived_observations d WHERE d.entity_id = l.entity_id) AS observation_count
            FROM limited l
            ORDER BY l.entity_code;
            """);

        return sql.ToString();
    }

    public IReadOnlyList<EntitySummary> GetEntities(string? q, string? type, int limit)
    {
        limit = Math.Clamp(limit, 1, AnalyticsLimits.MaxRows);
        using var connection = Open();
        var sql = EntitiesSql(q, type);

        var list = new List<EntitySummary>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (!string.IsNullOrEmpty(q))
        {
            command.Parameters.AddWithValue("@q", q);
        }

        if (!string.IsNullOrEmpty(type))
        {
            command.Parameters.AddWithValue("@type", type);
        }

        command.Parameters.AddWithValue("@limit", limit);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new EntitySummary(
                EntityCode: reader.GetString(0),
                EntityName: reader.GetString(1),
                EntityType: reader.GetString(2),
                IsAggregate: Int(reader, 3),
                AliasCount: Int(reader, 4),
                ObservationCount: Int(reader, 5)));
        }

        return list;
    }

    public IReadOnlyList<RunSummary> GetRuns(int limit)
    {
        limit = Math.Clamp(limit, 1, AnalyticsLimits.MaxRows);
        using var connection = Open();
        const string sql = """
            SELECT run_id, run_timestamp, status, execution_seconds, metrics_extracted, observations_upserted, observations_skipped, tiers_written
            FROM dbe_pipeline_runs
            ORDER BY run_id DESC
            LIMIT @limit;
            """;

        var list = new List<RunSummary>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@limit", limit);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new RunSummary(
                RunId: Long(reader, 0),
                RunTimestamp: reader.GetString(1),
                Status: reader.GetString(2),
                ExecutionSeconds: reader.GetDouble(3),
                MetricsExtracted: Int(reader, 4),
                ObservationsUpserted: Int(reader, 5),
                ObservationsSkipped: Int(reader, 6),
                TiersWritten: reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return list;
    }

    // ---- Growth (year-over-year or CAGR) ----

    public IReadOnlyList<GrowthPoint> GetGrowth(string metricCode, string entityCode, string kind, int periods)
    {
        periods = Math.Clamp(periods, 1, AnalyticsLimits.MaxPeriods);
        var yoy = string.Equals(kind, "yoy", StringComparison.OrdinalIgnoreCase);
        var cagr = string.Equals(kind, "cagr", StringComparison.OrdinalIgnoreCase);
        if (!yoy && !cagr)
        {
            throw new ArgumentException("kind must be 'yoy' or 'cagr'.", nameof(kind));
        }

        using var connection = Open();
        using var command = connection.CreateCommand();

        // Get all observations for the metric/entity ordered by start_date
        command.CommandText = @"
            SELECT start_date, val
            FROM v_observations_all
            WHERE metric_id = (SELECT metric_id FROM dbe_metrics WHERE metric_code = @metric)
              AND entity_id = (SELECT entity_id FROM dbe_entities WHERE entity_code = @entity)
            ORDER BY start_date ASC";
        command.Parameters.AddWithValue("@metric", metricCode);
        command.Parameters.AddWithValue("@entity", entityCode);

        var points = new List<(DateOnly StartDate, double Val)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            points.Add((
                DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetDouble(1)));
        }

        var results = new List<GrowthPoint>();
        if (yoy)
        {
            // Same calendar period one year earlier. Matching month/day keeps annual,
            // quarterly (Jan/Apr/Jul/Oct 1) and monthly rows aligned; an adjacent row
            // (Q4 -> Q1, Dec -> Jan) is not a year-over-year comparison.
            var byPeriod = new Dictionary<(int Year, int Month, int Day), double>();
            foreach (var point in points)
            {
                byPeriod[(point.StartDate.Year, point.StartDate.Month, point.StartDate.Day)] = point.Val;
            }

            foreach (var current in points)
            {
                var key = (current.StartDate.Year - 1, current.StartDate.Month, current.StartDate.Day);
                if (!byPeriod.TryGetValue(key, out var previous) || previous == 0)
                {
                    continue;
                }

                var growth = (current.Val - previous) / Math.Abs(previous) * 100.0;
                if (!double.IsFinite(growth))
                {
                    continue;
                }

                results.Add(new GrowthPoint(
                    current.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    current.Val,
                    growth));
            }

            return results.TakeLast(periods).ToList();
        }

        // CAGR over the full range, using actual elapsed years rather than the year-string
        // difference, and only for strictly positive endpoints.
        if (points.Count >= 2)
        {
            var first = points[0];
            var last = points[^1];
            var years = (last.StartDate.DayNumber - first.StartDate.DayNumber) / 365.25;
            if (years >= 1 && first.Val > 0 && last.Val > 0)
            {
                var rate = (Math.Pow(last.Val / first.Val, 1.0 / years) - 1.0) * 100.0;
                if (double.IsFinite(rate))
                {
                    results.Add(new GrowthPoint(
                        last.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        last.Val,
                        rate));
                }
            }
        }

        return results.Take(periods).ToList();
    }

    public IReadOnlyList<RankingRow> GetRanking(string metricCode, string period, string direction, int limit)
    {
        limit = Math.Clamp(limit, 1, AnalyticsLimits.MaxRankingRows);
        var order = string.Equals(direction, "desc", StringComparison.OrdinalIgnoreCase) ? "DESC" : "ASC";
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT e.entity_code, e.entity_name, o.val
            FROM v_observations_all o
            JOIN dbe_entities e ON o.entity_id = e.entity_id
            WHERE o.metric_id = (SELECT metric_id FROM dbe_metrics WHERE metric_code = @metric)
              AND o.start_date = @period
              AND e.is_active = 1
              AND e.is_aggregate = 0
              AND e.entity_name <> e.entity_code
            ORDER BY o.val " + order + @", e.entity_code, o.source_kind, o.end_date, o.id
            LIMIT @limit";
        command.Parameters.AddWithValue("@metric", metricCode);
        command.Parameters.AddWithValue("@period", period);
        command.Parameters.AddWithValue("@limit", limit);

        var list = new List<RankingRow>();
        using var reader = command.ExecuteReader();
        var rank = 1;
        using (reader)
        {
            while (reader.Read())
            {
                list.Add(new RankingRow(
                    rank++,
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetDouble(2),
                    period));
            }
        }
        return list;
    }

    private const int MinimumCorrelationN = 3;

    /// <summary>
    /// Cross-sectional Pearson correlation across entities at one exact period. A coefficient
    /// needs at least <see cref="MinimumCorrelationN"/> entities; with fewer, or with zero
    /// variance in either metric, <see cref="CorrelationResult.Correlation"/> is null rather
    /// than a misleading number. <paramref name="period"/> is an exact ISO-8601
    /// (<c>yyyy-MM-dd</c>) <c>start_date</c>.
    /// </summary>
    public IReadOnlyList<CorrelationResult> GetCorrelation(string metricCode1, string metricCode2, string period)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        // One latest row per (metric, entity, start_date): raw observations only, aggregate
        // and inactive/placeholder entities excluded so N counts real, distinct entities.
        command.CommandText = """
            WITH candidate AS (
                SELECT o.metric_id, o.entity_id, o.start_date, o.end_date, o.val,
                       ROW_NUMBER() OVER (
                           PARTITION BY o.metric_id, o.entity_id, o.start_date
                           ORDER BY o.end_date DESC, o.id DESC) AS rn
                FROM dbe_observations o
                WHERE o.start_date = @period
            ),
            picked AS (
                SELECT c.metric_id, c.entity_id, c.val
                FROM candidate c
                WHERE c.rn = 1
            )
            SELECT p1.val, p2.val
            FROM picked p1
            JOIN picked p2 ON p2.entity_id = p1.entity_id
            JOIN dbe_metrics m1 ON m1.metric_id = p1.metric_id
            JOIN dbe_metrics m2 ON m2.metric_id = p2.metric_id
            JOIN dbe_entities e ON e.entity_id = p1.entity_id
            WHERE m1.metric_code = @metric1
              AND m2.metric_code = @metric2
              AND e.is_active = 1
              AND e.is_aggregate = 0
              AND e.entity_name <> e.entity_code;
            """;
        command.Parameters.AddWithValue("@metric1", metricCode1);
        command.Parameters.AddWithValue("@metric2", metricCode2);
        command.Parameters.AddWithValue("@period", period);

        var pairs = new List<(double X, double Y)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            pairs.Add((reader.GetDouble(0), reader.GetDouble(1)));
        }

        if (pairs.Count == 0)
            return new List<CorrelationResult>();

        if (pairs.Count < MinimumCorrelationN)
            return [Correlation(metricCode1, metricCode2, period, pairs.Count, null)];

        // Two-pass Pearson: stable for large values where the one-pass n*sumXY - sumX*sumY
        // form loses precision.
        var meanX = pairs.Average(p => p.X);
        var meanY = pairs.Average(p => p.Y);
        double sxx = 0, syy = 0, sxy = 0;
        foreach (var (x, y) in pairs)
        {
            var dx = x - meanX;
            var dy = y - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        if (sxx <= 0 || syy <= 0)
            return [Correlation(metricCode1, metricCode2, period, pairs.Count, null)];

        var r = sxy / Math.Sqrt(sxx * syy);
        var correlation = double.IsFinite(r) ? Math.Clamp(r, -1, 1) : (double?)null;
        return [Correlation(metricCode1, metricCode2, period, pairs.Count, correlation)];
    }

    private static CorrelationResult Correlation(string metricCode1, string metricCode2, string period, int n, double? correlation)
        => new(metricCode1, metricCode2, period, n, correlation);

    public IReadOnlyList<FreshnessRecord> GetFreshness()
    {
        using var connection = Open();
        // Compute the lag in C#: dates are stored as ISO-8601 text, so date math stays
        // independent of SQLite's strftime type handling.
        var freshnessSql = @"
            SELECT m.metric_code, MAX(o.start_date) AS latest, COUNT(o.id) AS row_count
            FROM dbe_metrics m
            LEFT JOIN dbe_observations o ON m.metric_id = o.metric_id
            GROUP BY m.metric_code
            ORDER BY m.metric_code";
        using var command = connection.CreateCommand();
        command.CommandText = freshnessSql;

        var list = new List<FreshnessRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var latest = reader.IsDBNull(1) ? null : reader.GetString(1);
            int? lag = null;
            if (latest is not null && latest.Length >= 4 && int.TryParse(latest[..4], CultureInfo.InvariantCulture, out var year))
            {
                lag = DateTime.UtcNow.Year - year;
            }

            list.Add(new FreshnessRecord(
                reader.GetString(0),
                latest,
                reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
                lag));
        }
        return list;
    }

    private static SeriesPoint Series(System.Data.Common.DbDataReader reader, bool withSourceKind)
        => new(
            EntityCode: reader.GetString(0),
            MetricCode: reader.GetString(1),
            Period: reader.GetString(2),
            Value: reader.GetDouble(3),
            Unit: reader.IsDBNull(4) ? null : reader.GetString(4),
            PeriodStr: reader.IsDBNull(5) ? null : reader.GetString(5),
            SourceKind: withSourceKind ? reader.IsDBNull(6) ? "raw" : reader.GetString(6) : "raw");

    private static LatestSnapshotRow Snapshot(System.Data.Common.DbDataReader reader)
        => new(
            CountryCode: reader.GetString(0),
            CountryName: reader.GetString(1),
            MetricCode: reader.GetString(2),
            MetricName: reader.GetString(3),
            Category: reader.GetString(4),
            Frequency: reader.GetString(5),
            BaseUnit: reader.GetString(6),
            Value: reader.GetDouble(7),
            Period: reader.GetString(8),
            SourceKind: reader.IsDBNull(9) ? "raw" : reader.GetString(9));

    // SQLite may surface counts as long.
    private static int Int(System.Data.Common.DbDataReader reader, int ordinal)
        => Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static long Long(System.Data.Common.DbDataReader reader, int ordinal)
        => Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
}
