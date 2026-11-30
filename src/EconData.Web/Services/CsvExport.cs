using System.Globalization;
using EconData.Core.Analytics;

namespace EconData.Web.Services;

/// <summary>Writes series points as RFC 4180-style CSV.</summary>
public static class CsvExport
{
    private const string Header = "entity_code,metric_code,period,value,unit,period_str,source_kind";

    private static readonly char[] SpecialChars = { ',', '"', '\r', '\n' };

    public static async Task WriteAsync(TextWriter writer, IReadOnlyList<SeriesPoint> points, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(points);

        cancellationToken.ThrowIfCancellationRequested();
        await writer.WriteLineAsync(Header).ConfigureAwait(false);
        foreach (var point in points)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = string.Join(
                ',',
                Field(point.EntityCode),
                Field(point.MetricCode),
                Field(point.Period),
                Field(point.Value.ToString(CultureInfo.InvariantCulture), neutralizeFormula: false),
                Field(point.Unit),
                Field(point.PeriodStr),
                Field(point.SourceKind));
            await writer.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    private static string Field(string? value, bool neutralizeFormula = true)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var safe = neutralizeFormula && value[0] is '=' or '+' or '-' or '@'
            ? "'" + value
            : value;
        return safe.IndexOfAny(SpecialChars) >= 0
            ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : safe;
    }
}
