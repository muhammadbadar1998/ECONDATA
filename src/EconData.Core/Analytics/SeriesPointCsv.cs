using System.Globalization;
using System.Text;

namespace EconData.Core.Analytics;

/// <summary>RFC 4180 CSV serialization of <see cref="SeriesPoint"/> rows.</summary>
public static class SeriesPointCsv
{
    public const string Header = "entity_code,metric_code,period,value,unit,period_str,source_kind";

    public static string Format(IEnumerable<SeriesPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        var builder = new StringBuilder(Header).Append('\n');
        foreach (var point in points)
        {
            builder
                .Append(Escape(point.EntityCode)).Append(',')
                .Append(Escape(point.MetricCode)).Append(',')
                .Append(Escape(point.Period)).Append(',')
                .Append(point.Value.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Escape(point.Unit)).Append(',')
                .Append(Escape(point.PeriodStr)).Append(',')
                .Append(Escape(point.SourceKind)).Append('\n');
        }

        return builder.ToString();
    }

    private static string Escape(string? field)
    {
        if (string.IsNullOrEmpty(field))
        {
            return string.Empty;
        }

        return field.AsSpan().IndexOfAny(",\"\r\n") < 0
            ? field
            : "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
