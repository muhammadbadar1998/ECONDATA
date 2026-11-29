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
    private readonly TimeProvider _time;
    private readonly TimeSpan _ttl;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<object>> _inflight = new(StringComparer.Ordinal);
    private long _generation;

    public WebReadModel(
        AnalyticsService analytics,
        LakeStatusService lake,
        TimeProvider? time = null,
        TimeSpan? ttl = null)
    {
        ArgumentNullException.ThrowIfNull(analytics);
        ArgumentNullException.ThrowIfNull(lake);
        _analytics = analytics;
        _lake = lake;
        _time = time ?? TimeProvider.System;
        _ttl = ttl ?? DefaultTtl;
    }

    public Task<OverviewStats> GetOverviewAsync(CancellationToken cancellationToken = default)
        => ReadAsync("overview", _ => Task.FromResult(_analytics.GetOverview()), cancellationToken);

    public Task<IReadOnlyList<MetricCoverage>> GetCoverageAsync(CancellationToken cancellationToken = default)
        => ReadAsync("coverage", _ => Task.FromResult(_analytics.GetMetricCoverage()), cancellationToken);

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

        return ReadAsync(
            $"entities:{limit}",
            _ => Task.FromResult(_analytics.GetEntities(null, null, limit)),
            cancellationToken);
    }

    public Task<IReadOnlyList<SeriesPoint>> GetSeriesAsync(
        string entity,
        string metric,
        CancellationToken cancellationToken = default)
        => ReadAsync(
            $"series:{entity}|{metric}",
            _ => Task.FromResult(_analytics.GetSeries(entity, metric)),
            cancellationToken);

    public Task<IReadOnlyList<LatestSnapshotRow>> GetSnapshotAsync(
        string? entity,
        string? metric,
        string? category,
        int limit,
        CancellationToken cancellationToken = default)
        => ReadAsync(
            $"snapshot:{entity}|{metric}|{category}|{limit}",
            _ => Task.FromResult(_analytics.GetLatestSnapshot(entity, metric, category, limit)),
            cancellationToken);

    public Task<IReadOnlyList<RunSummary>> GetRunsAsync(int limit, CancellationToken cancellationToken = default)
        => ReadAsync($"runs:{limit}", _ => Task.FromResult(_analytics.GetRuns(limit)), cancellationToken);

    public Task<IReadOnlyList<FreshnessRecord>> GetFreshnessAsync(CancellationToken cancellationToken = default)
        => ReadAsync("freshness", _ => Task.FromResult(_analytics.GetFreshness()), cancellationToken);

    public Task<LakeStatus> GetLakeStatusAsync(CancellationToken cancellationToken = default)
        => ReadAsync("lake", token => _lake.GetAsync(token), cancellationToken);

    /// <summary>Drops every cached value; in-flight loads will not repopulate stale data.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _generation++;
            _cache.Clear();
        }
    }

    private async Task<T> ReadAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken cancellationToken)
        where T : notnull
    {
        Task<object> task;
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                if (entry.ExpiresAt > _time.GetUtcNow())
                {
                    return (T)entry.Value;
                }

                _cache.Remove(key);
            }

            if (!_inflight.TryGetValue(key, out var existing))
            {
                existing = LoadAsync(key, factory, _generation);
                _inflight[key] = existing;
            }

            task = existing;
        }

        return (T)await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<object> LoadAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        long generation)
        where T : notnull
    {
        try
        {
            var value = await Task.Run(() => factory(CancellationToken.None)).ConfigureAwait(false);
            var boxed = (object)value;
            lock (_gate)
            {
                if (generation == _generation)
                {
                    _cache[key] = new Entry(boxed, _time.GetUtcNow() + _ttl);
                }

                _inflight.Remove(key);
            }

            return boxed;
        }
        catch
        {
            lock (_gate)
            {
                _inflight.Remove(key);
            }

            throw;
        }
    }

    private sealed record Entry(object Value, DateTimeOffset ExpiresAt);
}
