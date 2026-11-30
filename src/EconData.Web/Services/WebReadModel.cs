using EconData.Core.Analytics;

namespace EconData.Web.Services;

/// <summary>
/// Shared, single-flight cache in front of the read-only analytics surfaces. Pages and
/// API endpoints use it so repeated navigation does not re-run the same aggregate
/// queries, and the database work runs on the thread pool instead of the circuit.
/// A completed pipeline job invalidates the cache (see <c>JobService</c>).
/// </summary>
public sealed class WebReadModel
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(30);

    private readonly AnalyticsService _analytics;
    private readonly LakeStatusService _lake;
    private readonly ReadThroughCache _cache;

    public WebReadModel(
        AnalyticsService analytics,
        LakeStatusService lake,
        TimeProvider? time = null,
        TimeSpan? ttl = null)
        : this(
            analytics,
            lake,
            new ReadThroughCache(
                time ?? TimeProvider.System,
                ttl ?? DefaultTtl,
                work => Task.Run(work)))
    {
    }

    internal WebReadModel(AnalyticsService analytics, LakeStatusService lake, ReadThroughCache cache)
    {
        ArgumentNullException.ThrowIfNull(analytics);
        ArgumentNullException.ThrowIfNull(lake);
        ArgumentNullException.ThrowIfNull(cache);
        _analytics = analytics;
        _lake = lake;
        _cache = cache;
    }

    public Task<OverviewStats> GetOverviewAsync(CancellationToken cancellationToken = default, bool bypassCache = false)
        => bypassCache
            ? Task.Run(_analytics.GetOverview, cancellationToken)
            : _cache.GetAsync("overview", _ => Task.FromResult(_analytics.GetOverview()), cancellationToken);

    public Task<IReadOnlyList<MetricCoverage>> GetCoverageAsync(CancellationToken cancellationToken = default, bool bypassCache = false)
        => bypassCache
            ? Task.Run(_analytics.GetMetricCoverage, cancellationToken)
            : _cache.GetAsync("coverage", _ => Task.FromResult(_analytics.GetMetricCoverage()), cancellationToken);

    public Task<IReadOnlyList<EntitySummary>> GetEntitiesAsync(
        string? q,
        string? type,
        int limit,
        CancellationToken cancellationToken = default,
        bool bypassCache = false)
    {
        if (bypassCache || !string.IsNullOrEmpty(q) || !string.IsNullOrEmpty(type))
        {
            // Free-text/type searches are one-off; run them off the circuit but do not
            // fill the cache with a key per keystroke.
            return Task.Run(() => _analytics.GetEntities(q, type, limit), cancellationToken);
        }

        return _cache.GetAsync(
            $"entities:{limit}",
            _ => Task.FromResult(_analytics.GetEntities(null, null, limit)),
            cancellationToken);
    }

    public Task<IReadOnlyList<SeriesPoint>> GetSeriesAsync(
        string entity,
        string metric,
        CancellationToken cancellationToken = default,
        bool bypassCache = false)
        => bypassCache
            ? Task.Run(() => _analytics.GetSeries(entity, metric), cancellationToken)
            : _cache.GetAsync(
                $"series:{entity}|{metric}",
                _ => Task.FromResult(_analytics.GetSeries(entity, metric)),
                cancellationToken);

    public Task<IReadOnlyList<LatestSnapshotRow>> GetSnapshotAsync(
        string? entity,
        string? metric,
        string? category,
        int limit,
        CancellationToken cancellationToken = default,
        bool bypassCache = false)
        => bypassCache
            ? Task.Run(() => _analytics.GetLatestSnapshot(entity, metric, category, limit), cancellationToken)
            : _cache.GetAsync(
                $"snapshot:{entity}|{metric}|{category}|{limit}",
                _ => Task.FromResult(_analytics.GetLatestSnapshot(entity, metric, category, limit)),
                cancellationToken);

    public Task<IReadOnlyList<RunSummary>> GetRunsAsync(int limit, CancellationToken cancellationToken = default, bool bypassCache = false)
        => bypassCache
            ? Task.Run(() => _analytics.GetRuns(limit), cancellationToken)
            : _cache.GetAsync($"runs:{limit}", _ => Task.FromResult(_analytics.GetRuns(limit)), cancellationToken);

    public Task<IReadOnlyList<FreshnessRecord>> GetFreshnessAsync(CancellationToken cancellationToken = default, bool bypassCache = false)
        => bypassCache
            ? Task.Run(_analytics.GetFreshness, cancellationToken)
            : _cache.GetAsync("freshness", _ => Task.FromResult(_analytics.GetFreshness()), cancellationToken);

    public Task<LakeStatus> GetLakeStatusAsync(CancellationToken cancellationToken = default, bool bypassCache = false)
        => bypassCache
            ? _lake.GetAsync(cancellationToken)
            : _cache.GetAsync("lake", token => _lake.GetAsync(token), cancellationToken);

    /// <summary>Drops every cached value; in-flight loads will not repopulate stale data.</summary>
    public void Invalidate() => _cache.Invalidate();
}
