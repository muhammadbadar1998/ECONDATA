namespace EconData.Web.Services;

/// <summary>
/// Single-flight, TTL cache with an injectable executor seam. Values are loaded at most
/// once per key concurrently, cached until the TTL expires, and dropped by
/// <see cref="Invalidate"/>. The in-flight placeholder is registered before the load can
/// start, so a load that completes synchronously can never leave a completed task behind.
/// </summary>
internal sealed class ReadThroughCache
{
    private readonly TimeProvider _time;
    private readonly TimeSpan _ttl;
    private readonly Func<Func<Task<object>>, Task<object>> _execute;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InFlight> _inflight = new(StringComparer.Ordinal);
    private long _generation;

    public ReadThroughCache(TimeProvider time, TimeSpan ttl, Func<Func<Task<object>>, Task<object>> execute)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(execute);
        _time = time;
        _ttl = ttl;
        _execute = execute;
    }

    public async Task<T> GetAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);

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

            if (!_inflight.TryGetValue(key, out var inflight) || inflight.Generation != _generation)
            {
                task = StartLoad(key, factory, _generation);
            }
            else
            {
                task = inflight.Task;
            }
        }

        return (T)await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Drops every cached value; in-flight loads will not repopulate stale data.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _generation++;
            _cache.Clear();
            _inflight.Clear();
        }
    }

    private Task<object> StartLoad<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        long generation)
        where T : notnull
    {
        var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Register before starting the load: a synchronously-completing load must remove the
        // same placeholder that is already visible to concurrent callers.
        _inflight[key] = new InFlight(generation, completion.Task);
        _ = CompleteLoadAsync(key, factory, generation, completion);
        return completion.Task;
    }

    private async Task CompleteLoadAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        long generation,
        TaskCompletionSource<object> completion)
        where T : notnull
    {
        try
        {
            var boxed = await _execute(
                async () => (object)await factory(CancellationToken.None).ConfigureAwait(false))
                .ConfigureAwait(false);

            lock (_gate)
            {
                if (generation == _generation)
                {
                    _cache[key] = new Entry(boxed, _time.GetUtcNow() + _ttl);
                }

                RemoveIfCurrent(key, completion);
            }

            completion.SetResult(boxed);
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                RemoveIfCurrent(key, completion);
            }

            completion.SetException(exception);
        }
    }

    private void RemoveIfCurrent(string key, TaskCompletionSource<object> completion)
    {
        if (_inflight.TryGetValue(key, out var current) && ReferenceEquals(current.Task, completion.Task))
        {
            _inflight.Remove(key);
        }
    }

    private sealed record InFlight(long Generation, Task<object> Task);

    private sealed record Entry(object Value, DateTimeOffset ExpiresAt);
}
