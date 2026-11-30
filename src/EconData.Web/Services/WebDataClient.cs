using EconData.Core.Analytics;
using EconData.Core.Chat;
using EconData.Core.Configuration;
using EconData.Web.Components;

namespace EconData.Web.Services;

/// <summary>
/// In-process data access for interactive pages. Pages render on the circuit and must not
/// call their own HTTP API; this adapter exposes the same shapes the endpoints return and
/// delegates to the real services.
/// </summary>
public sealed class WebDataClient
{
    private readonly WebReadModel _read;
    private readonly AnalyticsService _analytics;
    private readonly MetricsCatalog _catalog;
    private readonly DashboardLayoutStore _layouts;
    private readonly JobService _jobs;
    private readonly InMemoryLogSink _sink;

    public WebDataClient(
        WebReadModel read,
        AnalyticsService analytics,
        MetricsCatalog catalog,
        DashboardLayoutStore layouts,
        JobService jobs,
        InMemoryLogSink sink)
    {
        _read = read;
        _analytics = analytics;
        _catalog = catalog;
        _layouts = layouts;
        _jobs = jobs;
        _sink = sink;
    }

    public JobStatus GetJobStatus() => _jobs.Snapshot();

    public (bool Started, string JobId) StartJob(JobRequest request) => _jobs.TryStart(request);

    public bool CancelJob(string jobId) => _jobs.Cancel(jobId);

    public IReadOnlyList<LogEntry> GetJobLog(string jobId, long since)
        => string.Equals(_jobs.Snapshot().JobId, jobId, StringComparison.Ordinal)
            ? _sink.Snapshot(jobId, since)
            : Array.Empty<LogEntry>();

    public IReadOnlyList<MetricItem> GetMetrics()
        => _catalog.ByCode
            .Select(pair => new MetricItem(pair.Key, pair.Value.MetricName, pair.Value.Category, pair.Value.Frequency))
            .ToList();

    public Task<OverviewStats> GetOverviewAsync(CancellationToken cancellationToken = default)
        => _read.GetOverviewAsync(cancellationToken);

    public Task<IReadOnlyList<MetricCoverage>> GetCoverageAsync(CancellationToken cancellationToken = default)
        => _read.GetCoverageAsync(cancellationToken);

    public Task<IReadOnlyList<EntitySummary>> GetEntitiesAsync(string? query, string? type, int limit, CancellationToken cancellationToken = default)
        => _read.GetEntitiesAsync(query, type, limit, cancellationToken);

    public Task<IReadOnlyList<SeriesPoint>> GetSeriesAsync(string entity, string metric, CancellationToken cancellationToken = default)
        => _read.GetSeriesAsync(entity, metric, cancellationToken);

    public Task<IReadOnlyList<LatestSnapshotRow>> GetSnapshotAsync(string? entity, string? metric, string? category, int limit, CancellationToken cancellationToken = default)
        => _read.GetSnapshotAsync(entity, metric, category, limit, cancellationToken);

    public Task<IReadOnlyList<RunSummary>> GetRunsAsync(int limit, CancellationToken cancellationToken = default)
        => _read.GetRunsAsync(limit, cancellationToken);

    public Task<IReadOnlyList<FreshnessRecord>> GetFreshnessAsync(CancellationToken cancellationToken = default)
        => _read.GetFreshnessAsync(cancellationToken);

    public IReadOnlyList<GrowthPoint> GetGrowth(string metric, string entity, string kind, int periods)
        => _analytics.GetGrowth(metric, entity, kind, periods);

    public IReadOnlyList<RankingRow> GetRanking(string metric, string period, string direction, int limit)
        => _analytics.GetRanking(metric, period, direction, limit);

    public IReadOnlyList<CorrelationResult> GetCorrelation(string metricA, string metricB, string period)
        => _analytics.GetCorrelation(metricA, metricB, period);

    public DashboardLayout LoadLayout() => _layouts.Load();

    public DashboardLayoutLoadResult LoadLayoutWithStatus() => _layouts.LoadWithStatus();

    public async Task<string?> SaveLayoutAsync(DashboardLayout? layout)
    {
        if (layout is null)
        {
            return "Layout is required.";
        }

        var error = DashboardLayoutStore.Validate(layout);
        if (error is not null)
        {
            return error;
        }

        await _layouts.SaveAsync(layout).ConfigureAwait(false);
        return null;
    }

    public Task<DashboardSaveResult> TrySaveLayoutAsync(
        DashboardLayout layout,
        long expectedRevision,
        CancellationToken cancellationToken = default)
        => _layouts.TrySaveAsync(layout, expectedRevision, cancellationToken);
}
