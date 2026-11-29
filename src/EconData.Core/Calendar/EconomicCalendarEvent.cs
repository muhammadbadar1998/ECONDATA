namespace EconData.Core.Calendar;

/// <summary>A stored calendar event projected for the API, chat tool, and dashboard.</summary>
public sealed record EconomicCalendarEvent(
    long EventId,
    string EntityCode,
    string EventName,
    string? Category,
    DateTimeOffset ReleaseTimestamp,
    int Importance,
    string? ActualText,
    string? PreviousText,
    string? RevisedText,
    string? ForecastText,
    string? TeForecastText,
    double? ActualValue,
    string? Unit,
    string? Currency,
    string? SourceUrl);

/// <summary>Read seam for stored economic-calendar events.</summary>
public interface IEconomicCalendarReader
{
    IReadOnlyList<EconomicCalendarEvent> GetEvents(
        DateOnly from,
        DateOnly to,
        string? entityCode = null,
        string? category = null,
        int? minImportance = null,
        int limit = 200);
}
