namespace EconData.Core.Calendar;

/// <summary>A calendar event as published by the provider, before country mapping/storage.</summary>
public sealed record CalendarRawEvent(
    string SourceEventId,
    string CountryName,
    string EventName,
    string? Category,
    DateTimeOffset ReleaseTimestamp,
    string? ReferenceLabel,
    DateOnly? ReferenceDate,
    int Importance,
    string? ActualText,
    string? PreviousText,
    string? RevisedText,
    string? ForecastText,
    string? TeForecastText,
    double? ActualValue,
    double? PreviousValue,
    double? RevisedValue,
    double? ForecastValue,
    double? TeForecastValue,
    string? Unit,
    string? Currency,
    string? SourceName,
    string? SourceUrl,
    string? EventUrl,
    string? Ticker,
    string? Symbol,
    string? DateSpan,
    string? LastUpdate);

/// <summary>A calendar event joined to its canonical entity, ready for storage.</summary>
public sealed record CalendarEventRow(string EntityCode, CalendarRawEvent Event);
