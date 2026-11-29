using System.Globalization;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NLog;

namespace EconData.Web.Tests;

public class WebAppFixture : IAsyncLifetime
{
    private static readonly string[] DatabaseFileSuffixes = { "", "-wal", "-shm" };

    private readonly string _dbPath;
    private readonly ILogger _logger = LogManager.CreateNullLogger();
    private WebApplicationFactory<Program>? _factory;

    public HttpClient Client { get; private set; } = null!;

    public WebAppFixture()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "econdata-web-" + Guid.NewGuid().ToString("N") + ".db");
    }

    public async Task InitializeAsync()
    {
        var factory = new SqliteConnectionFactory(_dbPath);

        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var source = new FakeSource();
        var runner = new PipelineRunner(
            catalog,
            seed,
            factory,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            source,
            _logger);

        await runner.RunAsync(new[] { "gdp_usd" }, loadToDb: true);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<SqliteConnectionFactory>();
                    services.AddSingleton(new SqliteConnectionFactory(_dbPath));
                    services.RemoveAll<GoldTier>();
                    services.AddSingleton(new GoldTier(
                        Path.Combine(Path.GetTempPath(), "econdata-web-gold-" + Guid.NewGuid().ToString("N"), "econdata.duckdb"),
                        Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                        _logger));
                });
            });

        Client = _factory.CreateClient();
    }

    public async Task SeedCalendarEventAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={_dbPath}");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_economic_events
                (entity_id, source, source_event_id, event_name, category, release_ts, importance, actual_text, forecast_text, unit)
            VALUES
                ((SELECT entity_id FROM dbe_entities WHERE entity_code = 'USA'),
                 'TE', 'cal-test-1', 'Consumer Price Index', 'Inflation', '2024-01-15T13:30:00Z', 3, '3.4%', '3.2%', '%')
            ON CONFLICT(source, source_event_id) DO UPDATE SET actual_text = excluded.actual_text;
            """;
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        _factory?.Dispose();
        (_logger as IDisposable)?.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var suffix in DatabaseFileSuffixes)
        {
            var path = _dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        GC.SuppressFinalize(this);
    }

    private sealed class FakeSource : ISeriesSource
    {
        public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
            string metricCode,
            MetricsCatalog catalog,
            int limit = 1000,
            CancellationToken cancellationToken = default)
        {
            var series = new RawSeries(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2022", "2023", "2024" },
                new[] { "100", "200", "300" },
                "United States");
            return Task.FromResult<IReadOnlyList<RawSeries>>(new[] { series });
        }
    }
}
