using EconData.Core.Entities;

namespace EconData.Core.Data;

/// <summary>
/// Row builders shared by the SQLite loader and the DuckDB gold tier. Both stores have the
/// same registry columns; keeping the projection here means a column change is made once.
/// </summary>
public static class RegistryRows
{
    public static List<object?[]> Entities(IReadOnlyList<EntitySeedRow> entities)
        => entities
            .Select(e => new object?[] { e.EntityCode, e.EntityName, e.EntityType, e.IsAggregate ? 1 : 0 })
            .ToList();

    public static List<object?[]> Aliases(
        IReadOnlyList<EntitySeedAlias> aliases,
        IReadOnlyDictionary<string, int> entityIds)
        => aliases
            .Where(a => entityIds.ContainsKey(a.EntityCode))
            .Select(a => new object?[] { entityIds[a.EntityCode], a.Provider, a.ProviderCode })
            .ToList();

    public static List<object?[]> Memberships(
        IReadOnlyDictionary<string, IReadOnlyList<string>> memberships,
        IReadOnlyDictionary<string, int> entityIds)
    {
        var rows = new List<object?[]>();
        foreach (var (aggregate, members) in memberships)
        {
            if (!entityIds.TryGetValue(aggregate, out var aggregateId))
            {
                continue;
            }

            foreach (var member in members)
            {
                if (entityIds.TryGetValue(member, out var memberId))
                {
                    rows.Add(new object?[] { aggregateId, memberId, "1900-01-01" });
                }
            }
        }

        return rows;
    }

    public static List<object?[]> Metrics(IReadOnlyList<MetricRecord> records)
        => records
            .Select(r => new object?[]
            {
                r.MetricCode, r.MetricName, r.Category, r.Frequency, r.BaseUnit,
                r.UnitNormalization, r.Description, r.IsAggregatable ? 1 : 0, r.AggregationMethod,
            })
            .ToList();

    public static List<object?[]> MetricSynonyms(
        IReadOnlyList<MetricRecord> records,
        IReadOnlyDictionary<string, int> metricIds)
    {
        var rows = new List<object?[]>();
        foreach (var record in records)
        {
            if (!metricIds.TryGetValue(record.MetricCode, out var metricId))
            {
                continue;
            }

            rows.AddRange(record.Synonyms.Select(synonym => new object?[] { metricId, synonym }));
        }

        return rows;
    }

    public static List<object?[]> Sources(
        IReadOnlyList<MetricRecord> records,
        IReadOnlyDictionary<string, int> metricIds)
        => records
            .Where(r => metricIds.ContainsKey(r.MetricCode))
            .Select(r => new object?[]
            {
                r.Provider, r.Dataset, r.IndicatorCode, metricIds[r.MetricCode], r.DimensionKey, r.EntityScope,
            })
            .ToList();
}
