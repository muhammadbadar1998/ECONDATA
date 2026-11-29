using EconData.Cli;
using EconData.Core.Calendar;
using EconData.Core.Data;
using EconData.Core.Entities;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

public class CalendarTests : IDisposable
{
    private static readonly string SchemaPath = Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql");

    private readonly string _dir;
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public CalendarTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-calendar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "calendar.db");
        _factory = new SqliteConnectionFactory(_dbPath);
        Assert.True(new SchemaInitializer(_factory, _logger).Initialize(SchemaPath));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        new DatabaseLoader(_factory, SchemaPath, _logger).SeedEntities(seed.Entities, seed.Aliases);
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ConfigMapsCountriesAndSkipsUnknown()
    {
        var config = CalendarConfig.Load(TestPaths.ConfigFile("calendar.json"));

        Assert.Equal(730, config.LookbackDays);
        Assert.Equal(90, config.LookaheadDays);
        Assert.Equal("USA", config.ResolveCountry("United States"));
        Assert.Equal("DEU", config.ResolveCountry("  Germany  "));
        Assert.Null(config.ResolveCountry("World"));
        Assert.Null(config.ResolveCountry("Atlantis"));
        Assert.Null(config.ResolveCountry(" "));
    }

    [Fact]
    public void ConfigMissingFileThrows()
    {
        Assert.Throws<ArgumentException>(() => CalendarConfig.Load(" "));
        Assert.Throws<FileNotFoundException>(() =>
            CalendarConfig.Load(Path.Combine(Path.GetTempPath(), "missing-calendar.json")));
    }

    [Fact]
    public void ParserHandlesFieldsMarkersAndInvalidRows()
    {
        const string json = """
            [
              {"CalendarId":"1","Date":"2024-01-05T13:30:00","Country":"United States","Event":"NFP","Category":"Labour","Importance":3,
               "Actual":"250K","Previous":"200K","Forecast":"220K","TEForecast":"210K","ReferenceDate":"2024-01-01","Reference":"Jan","Ticker":true},
              {"CalendarId":2,"Date":"2024-01-06","Country":"Germany","Event":"CPI","Importance":"2",
               "Actual":"1.2%","Previous":"-0.5","Forecast":"n/a"},
              {"CalendarId":"3","Date":"2024-01-07","Country":"France","Event":"GDP","Importance":true,"Actual":null},
              {"CalendarId":"4","Date":"2024-01-08","Country":"Spain","Event":"PMI","Importance":9,"Actual":"1,250","Revised":""},
              {"CalendarId":"8","Date":"2024-01-09","Country":"Italy","Event":"No importance"},
              {"Date":"2024-01-01","Event":"Missing id"},
              {"CalendarId":"5","Event":"Missing date"},
              {"CalendarId":"6","Date":"2024-01-01"},
              {"CalendarId":"7","Date":"not-a-date","Event":"Bad date"}
            ]
            """;

        var events = TradingEconomicsParser.Parse(json);

        Assert.Equal(5, events.Count);

        var nfp = events[0];
        Assert.Equal("1", nfp.SourceEventId);
        Assert.Equal(3, nfp.Importance);
        Assert.Equal(250, nfp.ActualValue);
        Assert.Equal(200, nfp.PreviousValue);
        Assert.Equal(220, nfp.ForecastValue);
        Assert.Equal(210, nfp.TeForecastValue);
        Assert.Equal(new DateOnly(2024, 1, 1), nfp.ReferenceDate);
        Assert.Equal("Jan", nfp.ReferenceLabel);
        Assert.Null(nfp.Ticker);
        Assert.Equal(new DateTimeOffset(2024, 1, 5, 13, 30, 0, TimeSpan.Zero), nfp.ReleaseTimestamp);

        Assert.Equal("2", events[1].SourceEventId);
        Assert.Equal(2, events[1].Importance);
        Assert.Equal(1.2, events[1].ActualValue);
        Assert.Equal(-0.5, events[1].PreviousValue);
        Assert.Null(events[1].ForecastValue);
        Assert.Null(events[1].ReferenceDate);

        Assert.Equal(0, events[2].Importance);
        Assert.Null(events[2].ActualText);

        Assert.Equal(3, events[3].Importance);
        Assert.Equal(1250, events[3].ActualValue);
        Assert.Null(events[3].RevisedValue);

        Assert.Equal(0, events[4].Importance);
    }

    [Fact]
    public void ParserRejectsNonArrayPayload()
    {
        Assert.Empty(TradingEconomicsParser.Parse("""{"unexpected":true}"""));
    }

    [Fact]
    public void StoreUpsertsIdempotentlyAndUpdatesRevisions()
    {
        var store = new EconomicEventStore(_factory, _logger);
        var row = new CalendarEventRow("USA", Raw("e1", "United States", actual: "250K", actualValue: 250));

        Assert.Equal(1, store.Upsert(new[] { row }));
        Assert.Equal(1, store.Count());

        var revised = new CalendarEventRow("USA", Raw("e1", "United States", actual: "260K", actualValue: 260));
        Assert.Equal(1, store.Upsert(new[] { revised }));
        Assert.Equal(1, store.Count());

        var stored = store.Get("e1");
        Assert.NotNull(stored);
        Assert.Equal("USA", stored!.EntityCode);
        Assert.Equal("Event", stored.EventName);
        Assert.Equal(new DateTimeOffset(2024, 1, 5, 13, 30, 0, TimeSpan.Zero), stored.ReleaseTimestamp);
        Assert.Equal(3, stored.Importance);
        Assert.Equal("260K", stored.ActualText);
        Assert.Equal(260, stored.ActualValue);
    }

    [Fact]
    public void StoreSkipsUnknownEntitiesAndEmptyInput()
    {
        var store = new EconomicEventStore(_factory, _logger);

        Assert.Equal(0, store.Upsert(Array.Empty<CalendarEventRow>()));
        Assert.Equal(0, store.Upsert(new[] { new CalendarEventRow("NOPE", Raw("x", "Nowhere")) }));
        Assert.Equal(0, store.Count());
        Assert.Null(store.Get("missing"));
    }

    [Fact]
    public void StoreQueriesCoverNullAndPopulatedColumns()
    {
        var store = new EconomicEventStore(_factory, _logger);
        store.Upsert(new[]
        {
            new CalendarEventRow("USA", PopulatedRaw("full", "United States")),
            new CalendarEventRow("DEU", Raw("minimal", "Germany")),
        });

        var from = new DateOnly(2024, 1, 1);
        var to = new DateOnly(2024, 1, 31);
        var all = store.GetEvents(from, to);

        Assert.Equal(2, all.Count);
        var full = all.Single(calendarEvent => calendarEvent.EntityCode == "USA");
        Assert.True(full.EventId > 0);
        Assert.Equal("Event full", full.EventName);
        Assert.Equal("Category", full.Category);
        Assert.Equal("1.0%", full.ActualText);
        Assert.Equal("0.9%", full.PreviousText);
        Assert.Equal("0.8%", full.RevisedText);
        Assert.Equal("1.1%", full.ForecastText);
        Assert.Equal("1.2%", full.TeForecastText);
        Assert.Equal(1.0, full.ActualValue);
        Assert.Equal("%", full.Unit);
        Assert.Equal("USD", full.Currency);
        Assert.Equal("https://source.test", full.SourceUrl);

        var minimal = all.Single(calendarEvent => calendarEvent.EntityCode == "DEU");
        Assert.Null(minimal.Category);
        Assert.Null(minimal.ActualText);
        Assert.Null(minimal.PreviousText);
        Assert.Null(minimal.RevisedText);
        Assert.Null(minimal.ForecastText);
        Assert.Null(minimal.TeForecastText);
        Assert.Null(minimal.ActualValue);
        Assert.Null(minimal.Unit);
        Assert.Null(minimal.Currency);
        Assert.Null(minimal.SourceUrl);

        Assert.Single(store.GetEvents(from, to, entityCode: "USA"));
        Assert.Single(store.GetEvents(from, to, category: "Category"));
        Assert.Empty(store.GetEvents(from, to, category: "Nope"));
        Assert.Equal(2, store.GetEvents(from, to, minImportance: 3).Count);
        Assert.Single(store.GetEvents(from, to, limit: 0));
    }

    [Fact]
    public async Task SyncChunksTheWindowAndSkipsUnmappedCountries()
    {
        var source = new FakeCalendarSource();
        source.Events.Add(Raw("e1", "United States"));
        source.Events.Add(Raw("e2", "World"));
        source.Events.Add(Raw("e3", "Atlantis"));
        var config = CalendarConfig.Load(TestPaths.ConfigFile("calendar.json"));
        var sync = new CalendarSyncService(source, new EconomicEventStore(_factory, _logger), config, _logger);

        var result = await sync.SyncAsync(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 10));

        Assert.Equal(3, result.Fetched);
        Assert.Equal(1, result.Mapped);
        Assert.Equal(1, result.Stored);
        Assert.Equal(2, result.Skipped);

        var chunked = new FakeCalendarSource();
        var chunkedSync = new CalendarSyncService(chunked, new EconomicEventStore(_factory, _logger), config, _logger);
        await chunkedSync.SyncAsync(new DateOnly(2024, 1, 1), new DateOnly(2024, 2, 15));

        Assert.Equal(2, chunked.Calls.Count);
        Assert.Equal((new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 30)), chunked.Calls[0]);
        Assert.Equal((new DateOnly(2024, 1, 31), new DateOnly(2024, 2, 15)), chunked.Calls[1]);
    }

    [Fact]
    public async Task SyncRejectsInvertedWindow()
    {
        var config = CalendarConfig.Load(TestPaths.ConfigFile("calendar.json"));
        var sync = new CalendarSyncService(new FakeCalendarSource(), new EconomicEventStore(_factory, _logger), config, _logger);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sync.SyncAsync(new DateOnly(2024, 2, 1), new DateOnly(2024, 1, 1)));
    }

    [Fact]
    public async Task TradingEconomicsSourceSkipsWithoutKeyOrCountries()
    {
        using var http = new HttpClient(new ThrowingHandler());
        var source = new TradingEconomicsCalendarSource(http, apiKey: string.Empty);

        Assert.Empty(await source.FetchAsync(new[] { "United States" }, new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31)));

        var keyed = new TradingEconomicsCalendarSource(http, apiKey: "key");
        Assert.Empty(await keyed.FetchAsync(Array.Empty<string>(), new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31)));
    }

    [Fact]
    public async Task TradingEconomicsSourceBuildsCountryPathAndParses()
    {
        var handler = new CannedHandler("""[{"CalendarId":"1","Date":"2024-01-05","Country":"United States","Event":"NFP","Importance":3}]""");
        using var http = new HttpClient(handler);
        var source = new TradingEconomicsCalendarSource(http, apiKey: "key", baseUrl: "https://te.test");

        var events = await source.FetchAsync(new[] { "United States" }, new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31));

        Assert.Single(events);
        Assert.Contains("/calendar/country/United%20States/2024-01-01/2024-01-31", handler.LastRequestUri!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal("te.test", handler.LastRequestUri.Host);
    }

    [Fact]
    public async Task CliCalendarSyncStoresEventsAndReportsCounts()
    {
        var source = new FakeCalendarSource();
        source.Events.Add(Raw("e1", "United States"));
        var output = new StringWriter();
        var error = new StringWriter();

        var exit = await Program.RunAsync(
            new[] { "calendar", "sync", "--from", "2024-01-01", "--to", "2024-01-10", "--db-path", _dbPath },
            TestPaths.RepoRoot,
            output,
            error,
            overrides: new CliOverrides(CalendarSource: source));

        Assert.Equal(0, exit);
        Assert.Contains("stored=1", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, new EconomicEventStore(_factory, _logger).Count());
    }

    [Fact]
    public async Task CliCalendarRejectsUnknownActionAndInvertedWindow()
    {
        var unknown = new StringWriter();
        var unknownExit = await Program.RunAsync(
            new[] { "calendar", "bogus", "--db-path", _dbPath },
            TestPaths.RepoRoot,
            new StringWriter(),
            unknown);
        Assert.Equal(1, unknownExit);
        Assert.Contains("Unknown calendar action", unknown.ToString(), StringComparison.Ordinal);

        var inverted = new StringWriter();
        var invertedExit = await Program.RunAsync(
            new[] { "calendar", "sync", "--from", "2024-02-01", "--to", "2024-01-01", "--db-path", _dbPath },
            TestPaths.RepoRoot,
            new StringWriter(),
            inverted,
            overrides: new CliOverrides(CalendarSource: new FakeCalendarSource()));
        Assert.Equal(1, invertedExit);
        Assert.Contains("--to must not precede --from", inverted.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliCalendarReportsSchemaInitializationFailure()
    {
        var error = new StringWriter();
        var exit = await Program.RunAsync(
            new[]
            {
                "calendar", "sync",
                "--from", "2024-01-01", "--to", "2024-01-10",
                "--db-path", _dbPath,
                "--schema", Path.Combine(_dir, "missing-schema.sql"),
            },
            TestPaths.RepoRoot,
            new StringWriter(),
            error,
            overrides: new CliOverrides(CalendarSource: new FakeCalendarSource()));

        Assert.Equal(1, exit);
        Assert.Contains("Failed to initialize", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliCalendarWithoutKeySucceedsWithZeroEvents()
    {
        var output = new StringWriter();
        var exit = await Program.RunAsync(
            new[] { "calendar", "sync", "--from", "2024-01-01", "--to", "2024-01-10", "--db-path", _dbPath },
            TestPaths.RepoRoot,
            output,
            new StringWriter());

        Assert.Equal(0, exit);
        Assert.Contains("fetched=0", output.ToString(), StringComparison.Ordinal);
    }

    private static CalendarRawEvent PopulatedRaw(string id, string country)
        => new(
            SourceEventId: id,
            CountryName: country,
            EventName: "Event " + id,
            Category: "Category",
            ReleaseTimestamp: new DateTimeOffset(2024, 1, 5, 13, 30, 0, TimeSpan.Zero),
            ReferenceLabel: "Ref",
            ReferenceDate: new DateOnly(2024, 1, 1),
            Importance: 3,
            ActualText: "1.0%",
            PreviousText: "0.9%",
            RevisedText: "0.8%",
            ForecastText: "1.1%",
            TeForecastText: "1.2%",
            ActualValue: 1.0,
            PreviousValue: 0.9,
            RevisedValue: 0.8,
            ForecastValue: 1.1,
            TeForecastValue: 1.2,
            Unit: "%",
            Currency: "USD",
            SourceName: "Source",
            SourceUrl: "https://source.test",
            EventUrl: "https://event.test",
            Ticker: "T",
            Symbol: "S",
            DateSpan: "Span",
            LastUpdate: "2024-01-05");

    private static CalendarRawEvent Raw(
        string id,
        string country,
        string eventName = "Event",
        string? actual = null,
        double? actualValue = null)
        => new(
            SourceEventId: id,
            CountryName: country,
            EventName: eventName,
            Category: null,
            ReleaseTimestamp: new DateTimeOffset(2024, 1, 5, 13, 30, 0, TimeSpan.Zero),
            ReferenceLabel: null,
            ReferenceDate: null,
            Importance: 3,
            ActualText: actual,
            PreviousText: null,
            RevisedText: null,
            ForecastText: null,
            TeForecastText: null,
            ActualValue: actualValue,
            PreviousValue: null,
            RevisedValue: null,
            ForecastValue: null,
            TeForecastValue: null,
            Unit: null,
            Currency: null,
            SourceName: null,
            SourceUrl: null,
            EventUrl: null,
            Ticker: null,
            Symbol: null,
            DateSpan: null,
            LastUpdate: null);

    private sealed class FakeCalendarSource : ICalendarEventsSource
    {
        public List<CalendarRawEvent> Events { get; } = new();
        public List<(DateOnly From, DateOnly To)> Calls { get; } = new();

        public Task<IReadOnlyList<CalendarRawEvent>> FetchAsync(
            IReadOnlyList<string> countries,
            DateOnly from,
            DateOnly to,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((from, to));
            return Task.FromResult<IReadOnlyList<CalendarRawEvent>>(Events);
        }
    }

    private sealed class CannedHandler : HttpMessageHandler
    {
        private readonly string _json;

        public CannedHandler(string json) => _json = json;

        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(_json, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("HTTP must not be called when the key or countries are missing.");
    }
}
