using System.Globalization;
using EconData.Core.Entities;

namespace EconData.Core.Data;

/// <summary>Shared row shapes for SQLite and gold observation writes.</summary>
internal static class ObservationWrite
{
    public static List<object?[]> MissingEntities(
        IReadOnlyList<ObservationRecord> observations,
        IReadOnlyDictionary<string, int> entityIds)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<object?[]>();
        foreach (var observation in observations)
        {
            if (!entityIds.ContainsKey(observation.EntityCode) && seen.Add(observation.EntityCode))
            {
                missing.Add(new object?[]
                {
                    observation.EntityCode,
                    string.IsNullOrEmpty(observation.EntityName) ? observation.EntityCode : observation.EntityName,
                    "country",
                    0,
                });
            }
        }

        return missing;
    }

    public static List<object?[]> Rows(
        IReadOnlyList<ObservationRecord> observations,
        IReadOnlyDictionary<string, int> entityIds,
        int metricId,
        int sourceId)
    {
        var rows = new List<object?[]>(observations.Count);
        foreach (var observation in observations)
        {
            rows.Add(new object?[]
            {
                metricId,
                entityIds[observation.EntityCode],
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

        return rows;
    }

    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatTimestamp(DateTimeOffset value)
        => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
