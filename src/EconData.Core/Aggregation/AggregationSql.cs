namespace EconData.Core.Aggregation;

/// <summary>
/// The single derived-aggregation query shared by SQLite and DuckDB. Produces one row per
/// (aggregate entity, start_date, end_date) bucket that covers at least half of the
/// contributing members, together with the member count and covered count.
/// </summary>
public static class AggregationSql
{
    /// <param name="mean">Average when true, sum otherwise.</param>
    /// <param name="metricPlaceholder">Store-specific parameter token for the metric id.</param>
    public static string Build(bool mean, string metricPlaceholder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metricPlaceholder);
        var valueFunction = mean ? "avg" : "sum";
        return $"""
            WITH members_with_data AS (
                SELECT DISTINCT o.entity_id AS entity_id
                FROM dbe_observations o
                WHERE o.metric_id = {metricPlaceholder}
            ),
            pairs AS (
                SELECT
                    mem.aggregate_entity_id AS agg_id,
                    mem.member_entity_id AS member_id,
                    o.start_date AS start_date,
                    o.end_date AS end_date,
                    o.val AS val
                FROM dbe_entity_membership mem
                JOIN dbe_observations o ON o.entity_id = mem.member_entity_id
                JOIN members_with_data mwd ON mwd.entity_id = mem.member_entity_id
                WHERE o.metric_id = {metricPlaceholder}
            ),
            totals AS (
                SELECT p.agg_id AS agg_id,
                       COUNT(DISTINCT p.member_id) AS member_count
                FROM pairs p
                GROUP BY p.agg_id
            ),
            buckets AS (
                SELECT p.agg_id AS agg_id,
                       p.start_date AS start_date,
                       p.end_date AS end_date,
                       {valueFunction}(p.val) AS val,
                       COUNT(DISTINCT p.member_id) AS covered
                FROM pairs p
                GROUP BY p.agg_id, p.start_date, p.end_date
            )
            SELECT b.agg_id, b.start_date, b.end_date, b.val, b.covered, t.member_count
            FROM buckets b
            JOIN totals t ON t.agg_id = b.agg_id
            WHERE b.covered * 2 >= t.member_count
            """;
    }
}
