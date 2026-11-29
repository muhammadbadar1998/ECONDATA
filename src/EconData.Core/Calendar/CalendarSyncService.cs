using NLog;

namespace EconData.Core.Calendar;

/// <summary>Result counters for one calendar sync.</summary>
public sealed record CalendarSyncResult(int Fetched, int Mapped, int Stored, int Skipped);

/// <summary>Fetches a date window in chunks, maps countries, and upserts events idempotently.</summary>
public sealed class CalendarSyncService
{
    private const int ChunkDays = 30;

    private readonly ICalendarEventsSource _source;
    private readonly EconomicEventStore _store;
    private readonly CalendarConfig _config;
    private readonly ILogger _logger;

    public CalendarSyncService(
        ICalendarEventsSource source,
        EconomicEventStore store,
        CalendarConfig config,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);
        _source = source;
        _store = store;
        _config = config;
        _logger = logger;
    }

    public async Task<CalendarSyncResult> SyncAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (to < from)
        {
            throw new ArgumentException("The calendar sync end date precedes the start date.", nameof(to));
        }

        var countries = _config.Countries.Keys.ToList();
        var rows = new List<CalendarEventRow>();
        var fetched = 0;
        var skipped = 0;

        for (var start = from; start <= to; start = start.AddDays(ChunkDays))
        {
            var end = start.AddDays(ChunkDays - 1);
            if (end > to)
            {
                end = to;
            }

            var events = await _source.FetchAsync(countries, start, end, cancellationToken).ConfigureAwait(false);
            fetched += events.Count;
            foreach (var calendarEvent in events)
            {
                var entityCode = _config.ResolveCountry(calendarEvent.CountryName);
                if (entityCode is null)
                {
                    skipped++;
                    continue;
                }

                rows.Add(new CalendarEventRow(entityCode, calendarEvent));
            }
        }

        var stored = _store.Upsert(rows);
        skipped += rows.Count - stored;
        _logger.Info(
            "Calendar sync {From}..{To}: fetched={Fetched}, mapped={Mapped}, stored={Stored}, skipped={Skipped}.",
            from,
            to,
            fetched,
            rows.Count,
            stored,
            skipped);
        return new CalendarSyncResult(fetched, rows.Count, stored, skipped);
    }
}
