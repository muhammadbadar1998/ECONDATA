using System.Data.Common;
using System.Globalization;
using EconData.Core.Data;
using EconData.Core.Lake;

namespace EconData.Core.Catalog;

/// <summary>A series summary used to build one entity_metric document.</summary>
public sealed record CoverageRow(
    string EntityCode,
    string EntityName,
    string MetricCode,
    string MetricName,
    string Frequency,
    string BaseUnit,
    int ObsCount,
    int MinYear,
    int MaxYear,
    double LatestVal,
    int LatestYear,
    double MinVal,
    int MinValYear,
    double MaxVal,
    int MaxValYear,
    IReadOnlyList<CoveragePoint> RecentPoints);

public sealed record CoveragePoint(int Year, double Value);

/// <summary>
/// Reads the entity/metric coverage summaries that become vector documents. One SQL shape
/// runs on SQLite and DuckDB; rows are streamed in series order so only one series is
/// buffered at a time instead of materialising every observation.
/// </summary>
public sealed class CoverageReader
{
    private const string Sql = """
        SELECT
            e.entity_code, e.entity_name, m.metric_code, m.metric_name,
            m.frequency, m.base_unit, o.start_date, o.val
        FROM dbe_observations o
        JOIN dbe_entities e ON e.entity_id = o.entity_id
        JOIN dbe_metrics m ON m.metric_id = o.metric_id
        WHERE e.is_active = 1 AND o.val IS NOT NULL
        ORDER BY e.entity_code, m.metric_code, o.start_date DESC, o.val DESC
        """;

    private readonly SqliteConnectionFactory _factory;
    private readonly GoldTier? _gold;

    public CoverageReader(SqliteConnectionFactory factory, GoldTier? gold = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
        _gold = gold;
    }

    public IReadOnlyList<CoverageRow> Read(int recentPoints)
    {
        var useGold = _gold is not null && _gold.IsReady;
        var rows = ReadRows(useGold, Math.Max(1, recentPoints));
        if (!useGold && rows.Count == 0 && _gold is not null && _gold.Exists)
        {
            throw new InvalidOperationException(
                "Gold exists but is not ready, and SQLite has no observations. " +
                "Run `lake build-gold` or `lake import-from-sqlite` before rebuilding the vector catalog.");
        }

        return rows;
    }

    private List<CoverageRow> ReadRows(bool useGold, int recentPoints)
    {
        using var connection = useGold ? (DbConnection)_gold!.OpenReadOnly() : _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = Sql;
        using var reader = command.ExecuteReader();

        var rows = new List<CoverageRow>();
        var series = new List<(DateOnly Date, int Year, double Value)>();
        (string EntityCode, string EntityName, string MetricCode, string MetricName, string Frequency, string BaseUnit)? current = null;

        while (reader.Read())
        {
            var key = (
                EntityCode: reader.GetString(0),
                EntityName: reader.GetString(1),
                MetricCode: reader.GetString(2),
                MetricName: reader.GetString(3),
                Frequency: reader.GetString(4),
                BaseUnit: reader.GetString(5));

            if (current is not null && !string.Equals(current.Value.EntityCode, key.EntityCode, StringComparison.Ordinal)
                || current is not null && !string.Equals(current.Value.MetricCode, key.MetricCode, StringComparison.Ordinal))
            {
                rows.Add(Summarize(current!.Value, series, recentPoints));
                series.Clear();
            }

            current = key;
            series.Add(Parse(reader.GetString(6), reader.GetDouble(7)));
        }

        if (current is not null)
        {
            rows.Add(Summarize(current.Value, series, recentPoints));
        }

        rows.Sort((left, right) =>
        {
            var byEntity = string.CompareOrdinal(left.EntityCode, right.EntityCode);
            return byEntity != 0 ? byEntity : string.CompareOrdinal(left.MetricCode, right.MetricCode);
        });
        return rows;
    }

    private static (DateOnly Date, int Year, double Value) Parse(string startDate, double value)
    {
        var date = DateOnly.TryParseExact(startDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : new DateOnly(int.Parse(startDate[..4], CultureInfo.InvariantCulture), 1, 1);
        return (date, date.Year, value);
    }

    private static CoverageRow Summarize(
        (string EntityCode, string EntityName, string MetricCode, string MetricName, string Frequency, string BaseUnit) key,
        List<(DateOnly Date, int Year, double Value)> series,
        int recentPoints)
    {
        var latest = series[0];
        var minimum = series.OrderBy(item => item.Value).ThenByDescending(item => item.Year).First();
        var maximum = series.OrderByDescending(item => item.Value).ThenByDescending(item => item.Year).First();
        var recent = series.Take(recentPoints).Select(item => new CoveragePoint(item.Year, item.Value)).ToList();

        return new CoverageRow(
            key.EntityCode,
            key.EntityName,
            key.MetricCode,
            key.MetricName,
            key.Frequency,
            key.BaseUnit,
            series.Count,
            series.Min(item => item.Year),
            series.Max(item => item.Year),
            latest.Value,
            latest.Year,
            minimum.Value,
            minimum.Year,
            maximum.Value,
            maximum.Year,
            recent);
    }
}
