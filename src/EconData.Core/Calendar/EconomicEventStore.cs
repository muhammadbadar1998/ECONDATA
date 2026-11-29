using System.Globalization;
using EconData.Core.Data;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Core.Calendar;

/// <summary>A stored calendar event projected for reads and tests.</summary>
public sealed class StoredCalendarEvent
{
    public StoredCalendarEvent(
        string entityCode,
        string eventName,
        DateTimeOffset releaseTimestamp,
        int importance,
        string? actualText,
        double? actualValue)
    {
        EntityCode = entityCode;
        EventName = eventName;
        ReleaseTimestamp = releaseTimestamp;
        Importance = importance;
        ActualText = actualText;
        ActualValue = actualValue;
    }

    public string EntityCode { get; }
    public string EventName { get; }
    public DateTimeOffset ReleaseTimestamp { get; }
    public int Importance { get; }
    public string? ActualText { get; }
    public double? ActualValue { get; }
}

/// <summary>Upserts and reads the SQLite-only <c>dbe_economic_events</c> calendar store.</summary>
public sealed class EconomicEventStore : IEconomicCalendarReader
{
    public const string Source = "TE";

    private const string UpsertSql = """
        INSERT INTO dbe_economic_events
            (entity_id, source, source_event_id, event_name, category, release_ts, reference_label, reference_date, importance,
             actual_text, previous_text, revised_text, forecast_text, te_forecast_text,
             actual_val, previous_val, revised_val, forecast_val, te_forecast_val,
             unit, currency, source_name, source_url, event_url, ticker, symbol, date_span, last_update)
        VALUES
            (@entity_id, 'TE', @source_event_id, @event_name, @category, @release_ts, @reference_label, @reference_date, @importance,
             @actual_text, @previous_text, @revised_text, @forecast_text, @te_forecast_text,
             @actual_val, @previous_val, @revised_val, @forecast_val, @te_forecast_val,
             @unit, @currency, @source_name, @source_url, @event_url, @ticker, @symbol, @date_span, @last_update)
        ON CONFLICT(source, source_event_id) DO UPDATE SET
            entity_id = excluded.entity_id,
            event_name = excluded.event_name,
            category = excluded.category,
            release_ts = excluded.release_ts,
            reference_label = excluded.reference_label,
            reference_date = excluded.reference_date,
            importance = excluded.importance,
            actual_text = excluded.actual_text,
            previous_text = excluded.previous_text,
            revised_text = excluded.revised_text,
            forecast_text = excluded.forecast_text,
            te_forecast_text = excluded.te_forecast_text,
            actual_val = excluded.actual_val,
            previous_val = excluded.previous_val,
            revised_val = excluded.revised_val,
            forecast_val = excluded.forecast_val,
            te_forecast_val = excluded.te_forecast_val,
            unit = excluded.unit,
            currency = excluded.currency,
            source_name = excluded.source_name,
            source_url = excluded.source_url,
            event_url = excluded.event_url,
            ticker = excluded.ticker,
            symbol = excluded.symbol,
            date_span = excluded.date_span,
            last_update = excluded.last_update;
        """;

    private readonly SqliteConnectionFactory _factory;
    private readonly ILogger _logger;

    public EconomicEventStore(SqliteConnectionFactory factory, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(logger);
        _factory = factory;
        _logger = logger;
    }

    /// <summary>Upserts mapped events; rows whose entity is not seeded are skipped. Returns the stored count.</summary>
    public int Upsert(IReadOnlyList<CalendarEventRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return 0;
        }

        using var connection = _factory.Open();
        var entityIds = LoadEntityIds(connection);
        using var transaction = connection.BeginTransaction();
        var stored = 0;
        foreach (var row in rows)
        {
            if (!entityIds.TryGetValue(row.EntityCode, out var entityId))
            {
                continue;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = UpsertSql;
            Bind(command, entityId, row.Event);
            command.ExecuteNonQuery();
            stored++;
        }

        transaction.Commit();
        _logger.Info("Upserted {Stored}/{Rows} calendar events.", stored, rows.Count);
        return stored;
    }

    public long Count()
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM dbe_economic_events;";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public StoredCalendarEvent? Get(string sourceEventId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceEventId);
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT e.entity_code, v.event_name, v.release_ts, v.importance, v.actual_text, v.actual_val
            FROM dbe_economic_events v
            JOIN dbe_entities e ON e.entity_id = v.entity_id
            WHERE v.source = 'TE' AND v.source_event_id = @id;
            """;
        command.Parameters.AddWithValue("@id", sourceEventId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new StoredCalendarEvent(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetDouble(5));
    }

    public IReadOnlyList<EconomicCalendarEvent> GetEvents(
        DateOnly from,
        DateOnly to,
        string? entityCode = null,
        string? category = null,
        int? minImportance = null,
        int limit = 200)
    {
        var capped = Math.Clamp(limit, 1, 500);
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT v.event_id, e.entity_code, v.event_name, v.category, v.release_ts, v.importance,
                   v.actual_text, v.previous_text, v.revised_text, v.forecast_text, v.te_forecast_text,
                   v.actual_val, v.unit, v.currency, v.source_url
            FROM dbe_economic_events v
            JOIN dbe_entities e ON e.entity_id = v.entity_id
            WHERE v.release_ts >= @from AND v.release_ts < @to_before
              AND (@entity IS NULL OR e.entity_code = @entity)
              AND (@category IS NULL OR v.category = @category)
              AND (@min_importance IS NULL OR v.importance >= @min_importance)
            ORDER BY v.release_ts, v.event_id
            LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@from", TimestampStart(from));
        command.Parameters.AddWithValue("@to_before", TimestampStart(to.AddDays(1)));
        command.Parameters.AddWithValue("@entity", (object?)entityCode ?? DBNull.Value);
        command.Parameters.AddWithValue("@category", (object?)category ?? DBNull.Value);
        command.Parameters.AddWithValue("@min_importance", (object?)minImportance ?? DBNull.Value);
        command.Parameters.AddWithValue("@limit", capped);

        var events = new List<EconomicCalendarEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            events.Add(new EconomicCalendarEvent(
                EventId: reader.GetInt64(0),
                EntityCode: reader.GetString(1),
                EventName: reader.GetString(2),
                Category: reader.IsDBNull(3) ? null : reader.GetString(3),
                ReleaseTimestamp: DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                Importance: reader.GetInt32(5),
                ActualText: reader.IsDBNull(6) ? null : reader.GetString(6),
                PreviousText: reader.IsDBNull(7) ? null : reader.GetString(7),
                RevisedText: reader.IsDBNull(8) ? null : reader.GetString(8),
                ForecastText: reader.IsDBNull(9) ? null : reader.GetString(9),
                TeForecastText: reader.IsDBNull(10) ? null : reader.GetString(10),
                ActualValue: reader.IsDBNull(11) ? null : reader.GetDouble(11),
                Unit: reader.IsDBNull(12) ? null : reader.GetString(12),
                Currency: reader.IsDBNull(13) ? null : reader.GetString(13),
                SourceUrl: reader.IsDBNull(14) ? null : reader.GetString(14)));
        }

        return events;
    }

    private static string TimestampStart(DateOnly date)
        => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00Z";

    private static Dictionary<string, long> LoadEntityIds(SqliteConnection connection)
    {
        var ids = new Dictionary<string, long>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT entity_code, entity_id FROM dbe_entities;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids[reader.GetString(0)] = reader.GetInt64(1);
        }

        return ids;
    }

    private static void Bind(SqliteCommand command, long entityId, CalendarRawEvent value)
    {
        command.Parameters.AddWithValue("@entity_id", entityId);
        command.Parameters.AddWithValue("@source_event_id", value.SourceEventId);
        command.Parameters.AddWithValue("@event_name", value.EventName);
        command.Parameters.AddWithValue("@category", (object?)value.Category ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "@release_ts",
            value.ReleaseTimestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@reference_label", (object?)value.ReferenceLabel ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "@reference_date",
            value.ReferenceDate is { } date ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("@importance", value.Importance);
        command.Parameters.AddWithValue("@actual_text", (object?)value.ActualText ?? DBNull.Value);
        command.Parameters.AddWithValue("@previous_text", (object?)value.PreviousText ?? DBNull.Value);
        command.Parameters.AddWithValue("@revised_text", (object?)value.RevisedText ?? DBNull.Value);
        command.Parameters.AddWithValue("@forecast_text", (object?)value.ForecastText ?? DBNull.Value);
        command.Parameters.AddWithValue("@te_forecast_text", (object?)value.TeForecastText ?? DBNull.Value);
        command.Parameters.AddWithValue("@actual_val", (object?)value.ActualValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@previous_val", (object?)value.PreviousValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@revised_val", (object?)value.RevisedValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@forecast_val", (object?)value.ForecastValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@te_forecast_val", (object?)value.TeForecastValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@unit", (object?)value.Unit ?? DBNull.Value);
        command.Parameters.AddWithValue("@currency", (object?)value.Currency ?? DBNull.Value);
        command.Parameters.AddWithValue("@source_name", (object?)value.SourceName ?? DBNull.Value);
        command.Parameters.AddWithValue("@source_url", (object?)value.SourceUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("@event_url", (object?)value.EventUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("@ticker", (object?)value.Ticker ?? DBNull.Value);
        command.Parameters.AddWithValue("@symbol", (object?)value.Symbol ?? DBNull.Value);
        command.Parameters.AddWithValue("@date_span", (object?)value.DateSpan ?? DBNull.Value);
        command.Parameters.AddWithValue("@last_update", (object?)value.LastUpdate ?? DBNull.Value);
    }
}
