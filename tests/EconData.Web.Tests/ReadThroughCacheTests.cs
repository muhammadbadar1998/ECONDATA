using EconData.Web.Services;
using Xunit;

namespace EconData.Web.Tests;

/// <summary>
/// Deterministic regression tests for the single-flight/TTL cache behind
/// <see cref="WebReadModel"/>. The injected inline executor makes a load complete
/// synchronously, which is exactly the ordering that used to leave a completed task in
/// the in-flight map and serve expired values forever.
/// </summary>
public class ReadThroughCacheTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task FreshEntry_IsServedFromCache()
    {
        var time = new MutableTimeProvider();
        var calls = new Counter();
        var cache = new ReadThroughCache(time, Ttl, Inline);

        var first = await cache.GetAsync("k", _ => LoadValue(calls), default);
        var second = await cache.GetAsync("k", _ => LoadValue(calls), default);

        Assert.Same(first, second);
        Assert.Equal(1, calls.Value);
    }

    [Fact]
    public async Task ExpiredEntry_ReloadsWhenLoadCompletesSynchronously()
    {
        var time = new MutableTimeProvider();
        var calls = new Counter();
        var cache = new ReadThroughCache(time, Ttl, Inline);

        var first = await cache.GetAsync("k", _ => LoadValue(calls), default);
        time.Advance(Ttl + TimeSpan.FromSeconds(1));
        var second = await cache.GetAsync("k", _ => LoadValue(calls), default);

        Assert.NotSame(first, second);
        Assert.Equal(2, calls.Value);
    }

    [Fact]
    public async Task ConcurrentCallers_ShareSingleLoad()
    {
        var time = new MutableTimeProvider();
        var calls = new Counter();
        var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new ReadThroughCache(time, Ttl, Inline);

        Task<object> Load(CancellationToken _)
        {
            calls.Value++;
            return gate.Task;
        }

        var first = cache.GetAsync("k", Load, default);
        var second = cache.GetAsync("k", Load, default);
        Assert.Equal(1, calls.Value);

        var value = new object();
        gate.SetResult(value);

        var results = await Task.WhenAll(first, second);
        Assert.Same(value, results[0]);
        Assert.Same(results[0], results[1]);
    }

    [Fact]
    public async Task FailedLoad_IsNotCached()
    {
        var time = new MutableTimeProvider();
        var calls = new Counter();
        var cache = new ReadThroughCache(time, Ttl, Inline);

        Task<object> Fail(CancellationToken _)
        {
            calls.Value++;
            throw new InvalidOperationException("boom");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync("k", Fail, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync("k", Fail, default));

        Assert.Equal(2, calls.Value);
    }

    [Fact]
    public async Task InvalidatedInFlightLoad_IsNotCached()
    {
        var time = new MutableTimeProvider();
        var calls = new Counter();
        var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new ReadThroughCache(time, Ttl, Inline);

        var pending = cache.GetAsync("k", _ => gate.Task, default);
        cache.Invalidate();

        var stale = new object();
        gate.SetResult(stale);
        Assert.Same(stale, await pending);

        var fresh = await cache.GetAsync("k", _ => LoadValue(calls), default);
        Assert.NotSame(stale, fresh);
        Assert.Equal(1, calls.Value);
    }

    [Fact]
    public async Task CallerAfterInvalidate_StartsFreshLoadAndSurvivesStaleCompletion()
    {
        var time = new MutableTimeProvider();
        var calls = new Counter();
        var staleGate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var freshGate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new ReadThroughCache(time, Ttl, Inline);

        var stale = cache.GetAsync("k", _ => { calls.Value++; return staleGate.Task; }, default);
        cache.Invalidate();
        var fresh = cache.GetAsync("k", _ => { calls.Value++; return freshGate.Task; }, default);

        Assert.Equal(2, calls.Value);

        staleGate.SetResult("stale");
        Assert.Equal("stale", await stale);

        // The stale completion must not evict the post-invalidation load.
        var joined = cache.GetAsync("k", _ => { calls.Value++; return Task.FromResult<object>("unexpected"); }, default);
        Assert.Equal(2, calls.Value);

        freshGate.SetResult("fresh");
        Assert.Equal("fresh", await fresh);
        Assert.Equal("fresh", await joined);
    }

    private static Task<object> Inline(Func<Task<object>> work) => work();

    private static Task<object> LoadValue(Counter counter)
    {
        counter.Value++;
        return Task.FromResult<object>(new object());
    }

    private sealed class Counter
    {
        public int Value;
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
