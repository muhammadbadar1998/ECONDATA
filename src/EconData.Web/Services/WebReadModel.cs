using EconData.Core.Analytics;
using EconData.Core.Calendar;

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
    private readonly IEconomicCalendarReader? _calendar;

    public WebReadModel(
        AnalyticsService analytics,
        LakeStatusService lake,
        TimeProvider? time = null,
        TimeSpan? ttl = null,
        IEconomicCalendarReader? calendar = null)
        : this(
            analytics,
            lake,
            new ReadThroughCache(
                time ?? TimeProvider.System,
                ttl ?? DefaultTtl,
                work => Task.Run(work)),
            calendar)
    {
    }

    internal WebReadModel(
        AnalyticsService analytics,
        LakeStatusService lake,
        ReadThroughCache cache,
        IEconomicCalendarReader? calendar = null)
    {
        ArgumentNullException.ThrowIfNull(analytics);
        ArgumentNullException.ThrowIfNull(lake);
        ArgumentNullException.ThrowIfNull(cache);
        _analytics = analytics;
        _lake = lake;
        _cache = cache;
        _calendar = calendar;
    }

    public Task<OverviewStats> GetOverviewAsync(CancellationToken cancellationToken = default)
        => _cache.GetAsync("overview", _ => Task.FromResult(_analytics.GetOverview()), cancellationToken);

    public Task<IReadOnlyList<MetricCoverage>> GetCoverageAsync(CancellationToken cancellationToken = default)
        => _cache.GetAsync("coverage", _ => Task.FromResult(_analytics.GetMetricCoverage()), cancellationToken);

    public Task<IReadOnlyList<EntitySummary>> GetEntitiesAsync(
        string? q,
        string? type,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(q) || !string.IsNullOrEmpty(type))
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
        CancellationToken cancellationToken = default)
        => _cache.GetAsync(
            $"series:{entity}|{metric}",
            _ => Task.FromResult(_analytics.GetSeries(entity, metric)),
            cancellationToken);

    public Task<IReadOnlyList<LatestSnapshotRow>> GetSnapshotAsync(
        string? entity,
        string? metric,
        string? category,
        int limit,
        CancellationToken cancellationToken = default)
        => _cache.GetAsync(
            $"snapshot:{entity}|{metric}|{category}|{limit}",
            _ => Task.FromResult(_analytics.GetLatestSnapshot(entity, metric, category, limit)),
            cancellationToken);

    public Task<IReadOnlyList<RunSummary>> GetRunsAsync(int limit, CancellationToken cancellationToken = default)
        => _cache.GetAsync($"runs:{limit}", _ => Task.FromResult(_analytics.GetRuns(limit)), cancellationToken);

    public Task<IReadOnlyList<FreshnessRecord>> GetFreshnessAsync(CancellationToken cancellationToken = default)
        => _cache.GetAsync("freshness", _ => Task.FromResult(_analytics.GetFreshness()), cancellationToken);

    public Task<LakeStatus> GetLakeStatusAsync(CancellationToken cancellationToken = default)
        => _cache.GetAsync("lake", token => _lake.GetAsync(token), cancellationToken);

    public Task<IReadOnlyList<EconomicCalendarEvent>> GetCalendarAsync(
        DateOnly from,
        DateOnly to,
        string? entity,
        string? category,
        int? minImportance,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (_calendar is null)
        {
            return Task.FromResult<IReadOnlyList<EconomicCalendarEvent>>(Array.Empty<EconomicCalendarEvent>());
        }

        var key = $"calendar:{from:yyyy-MM-dd}|{to:yyyy-MM-dd}|{entity}|{category}|{minImportance}|{limit}";
        return _cache.GetAsync(
            key,
            _ => Task.FromResult(_calendar.GetEvents(from, to, entity, category, minImportance, limit)),
            cancellationToken);
    }

    /// <summary>Drops every cached value; in-flight loads will not repopulate stale data.</summary>
    public void Invalidate() => _cache.Invalidate();
}
