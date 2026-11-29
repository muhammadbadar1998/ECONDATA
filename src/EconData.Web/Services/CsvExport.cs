using System.Globalization;
using EconData.Core.Analytics;

namespace EconData.Web.Services;

/// <summary>Writes series points as RFC 4180-style CSV.</summary>
public static class CsvExport
{
    private const string Header = "entity_code,metric_code,period,value,unit,period_str,source_kind";

    public static async Task WriteAsync(TextWriter writer, IReadOnlyList<SeriesPoint> points)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(points);

        await writer.WriteLineAsync(Header).ConfigureAwait(false);
        foreach (var point in points)
        {
            var line = string.Join(
                ',',
                Field(point.EntityCode),
                Field(point.MetricCode),
                Field(point.Period),
                Field(point.Value.ToString(CultureInfo.InvariantCulture)),
                Field(point.Unit),
                Field(point.PeriodStr),
                Field(point.SourceKind));
            await writer.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    private static string Field(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}
