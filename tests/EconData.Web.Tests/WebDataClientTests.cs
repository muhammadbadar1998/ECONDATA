using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Lake;
using EconData.Web.Services;
using NLog;

namespace EconData.Web.Tests;

public class WebDataClientTests : IDisposable
{
    private readonly TempStore _store = new();
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    private WebDataClient Create(IJobExecutor executor)
    {
        var factory = new SqliteConnectionFactory(_store.DatabasePath);
        Assert.True(new SchemaInitializer(factory, _logger).Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));
        var lake = new LakePaths(_store.LakeRoot);
        lake.EnsureDirectories();
        var gold = new GoldTier(lake.GoldPath, Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"), _logger);
        var analytics = new AnalyticsService(factory);
        var read = new WebReadModel(analytics, new LakeStatusService(lake, gold, _logger));
        return new WebDataClient(
            read,
            analytics,
            MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")),
            new DashboardLayoutStore(_store.PathFor("dashboards.json")),
            new JobService(executor),
            new InMemoryLogSink());
    }

    [Fact]
    public async Task EveryPageReadAndLayoutRoundTripsInProcess()
    {
        var client = Create(new BlockingExecutor());

        Assert.Equal(JobState.Idle, client.GetJobStatus().State);
        var (started, jobId) = client.StartJob(new JobRequest(JobKind.Check, null, true, false));
        Assert.True(started);
        Assert.Equal(jobId, client.GetJobStatus().JobId);
        Assert.Empty(client.GetJobLog(jobId, 0));
        Assert.True(client.CancelJob(jobId));

        Assert.NotEmpty(client.GetMetrics());
        await client.GetOverviewAsync();
        await client.GetCoverageAsync();
        await client.GetEntitiesAsync(null, null, 10);
        await client.GetSeriesAsync("USA", "gdp_usd");
        await client.GetSnapshotAsync(null, null, null, 10);
        await client.GetRunsAsync(10);
        await client.GetFreshnessAsync();
        client.GetGrowth("gdp_usd", "USA", "yoy", 10);
        client.GetRanking("gdp_usd", "2024-01-01", "desc", 10);
        client.GetCorrelation("gdp_usd", "gdp_usd", "2024-01-01");

        Assert.NotNull(client.LoadLayout());
        Assert.NotNull(await client.SaveLayoutAsync(null));
        var invalid = new DashboardLayout(
            DashboardLayoutStore.CurrentVersion,
            new[]
            {
                new DashboardWidget("", "series", "bad", 0, 0, 1, 1, new DashboardWidgetConfig(null, null, null, null, null, null, null, null)),
            });
        Assert.NotNull(await client.SaveLayoutAsync(invalid));
        Assert.Null(await client.SaveLayoutAsync(DashboardLayoutStore.DefaultLayout()));
        Assert.True((await client.TrySaveLayoutAsync(DashboardLayoutStore.DefaultLayout(), 1)).Saved);
    }

    private sealed class BlockingExecutor : IJobExecutor
    {
        public async Task<JobResult> ExecuteAsync(
            JobRequest request,
            IProgress<JobProgressUpdate> progress,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new JobResult("unreachable", Success: true);
        }
    }
}
