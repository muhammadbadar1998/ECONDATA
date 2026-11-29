using System.Text;

namespace EconData.Core.Analytics;

/// <summary>
/// Shared analytics SQL. The latest-series CTE is defined once so the filtered snapshot and
/// entity ranking cannot drift: one row per (metric, entity), newest period first, and a raw
/// observation wins over a derived one when both share the newest period.
/// </summary>
internal static class AnalyticsQueries
{
    public static string LatestSeries(string predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return $"""
            WITH candidates AS (
                SELECT o.id AS id, o.metric_id AS metric_id, o.entity_id AS entity_id, o.val AS val,
                       o.start_date AS start_date, o.end_date AS end_date, 'raw' AS source_kind
                FROM dbe_observations o
                JOIN dbe_entities e ON e.entity_id = o.entity_id
                JOIN dbe_metrics m ON m.metric_id = o.metric_id
                {predicate}
                UNION ALL
                SELECT d.id AS id, d.metric_id AS metric_id, d.entity_id AS entity_id, d.val AS val,
                       d.start_date AS start_date, d.end_date AS end_date, 'derived' AS source_kind
                FROM dbe_derived_observations d
                JOIN dbe_entities e ON e.entity_id = d.entity_id
                JOIN dbe_metrics m ON m.metric_id = d.metric_id
                {predicate}
            ),
            ranked AS (
                SELECT metric_id, entity_id, val, start_date, source_kind,
                       ROW_NUMBER() OVER (
                           PARTITION BY metric_id, entity_id
                           ORDER BY start_date DESC, end_date DESC,
                                    CASE WHEN source_kind = 'raw' THEN 0 ELSE 1 END, id DESC) AS rank_no
                FROM candidates
            )
            SELECT e.entity_code AS country_code, e.entity_name AS country_name,
                   m.metric_code, m.metric_name, m.category, m.frequency, m.base_unit,
                   r.val AS value, r.start_date AS period, r.source_kind
            FROM ranked r
            JOIN dbe_entities e ON e.entity_id = r.entity_id
            JOIN dbe_metrics m ON m.metric_id = r.metric_id
            WHERE r.rank_no = 1
            """;
    }

    public static string SnapshotPredicate(string? entity, string? metric, string? category)
    {
        var predicate = new StringBuilder("WHERE e.is_active = 1");
        if (!string.IsNullOrEmpty(entity))
        {
            predicate.Append(" AND e.entity_code = @entity");
        }

        if (!string.IsNullOrEmpty(metric))
        {
            predicate.Append(" AND m.metric_code = @metric");
        }

        if (!string.IsNullOrEmpty(category))
        {
            predicate.Append(" AND m.category = @category");
        }

        return predicate.ToString();
    }
}
