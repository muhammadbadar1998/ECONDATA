using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EconData.Core.Calendar;

/// <summary>Parses the Trading Economics calendar JSON array into <see cref="CalendarRawEvent"/>s.</summary>
public static partial class TradingEconomicsParser
{
    [GeneratedRegex(@"^\s*([+-]?\d[\d,]*(?:\.\d+)?)")]
    private static partial Regex LeadingNumberRegex();

    public static IReadOnlyList<CalendarRawEvent> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<CalendarRawEvent>();
        }

        var events = new List<CalendarRawEvent>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var sourceEventId = Text(element, "CalendarId");
            var eventName = Text(element, "Event");
            if (string.IsNullOrWhiteSpace(sourceEventId)
                || string.IsNullOrWhiteSpace(eventName)
                || !TryTimestamp(Text(element, "Date"), out var releaseTimestamp))
            {
                continue;
            }

            var actual = Text(element, "Actual");
            var previous = Text(element, "Previous");
            var revised = Text(element, "Revised");
            var forecast = Text(element, "Forecast");
            var teForecast = Text(element, "TEForecast");

            events.Add(new CalendarRawEvent(
                SourceEventId: sourceEventId,
                CountryName: Text(element, "Country") ?? string.Empty,
                EventName: eventName,
                Category: Text(element, "Category"),
                ReleaseTimestamp: releaseTimestamp,
                ReferenceLabel: Text(element, "Reference") ?? Text(element, "ReferenceLabel"),
                ReferenceDate: DateOnly.TryParse(
                    Text(element, "ReferenceDate"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var referenceDate)
                    ? referenceDate
                    : null,
                Importance: Importance(element),
                ActualText: actual,
                PreviousText: previous,
                RevisedText: revised,
                ForecastText: forecast,
                TeForecastText: teForecast,
                ActualValue: Number(actual),
                PreviousValue: Number(previous),
                RevisedValue: Number(revised),
                ForecastValue: Number(forecast),
                TeForecastValue: Number(teForecast),
                Unit: Text(element, "Unit"),
                Currency: Text(element, "Currency"),
                SourceName: Text(element, "Source"),
                SourceUrl: Text(element, "SourceURL"),
                EventUrl: Text(element, "URL"),
                Ticker: Text(element, "Ticker"),
                Symbol: Text(element, "Symbol"),
                DateSpan: Text(element, "DateSpan"),
                LastUpdate: Text(element, "LastUpdate")));
        }

        return events;
    }

    private static string? Text(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static bool TryTimestamp(string? text, out DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            timestamp = default;
            return false;
        }

        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out timestamp);
    }

    private static int Importance(JsonElement element)
    {
        if (!element.TryGetProperty("Importance", out var value))
        {
            return 0;
        }

        var importance = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0,
        };
        return Math.Clamp(importance, 0, 3);
    }

    private static double? Number(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = LeadingNumberRegex().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var normalized = match.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal);
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
