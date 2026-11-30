using System.Net;
using System.Net.Http.Headers;
using System.Text;
using EconData.Core.Extraction;
using NLog;

namespace EconData.Tests;

/// <summary>
/// Retry classification for the shared HTTP JSON fetcher: permanent 4xx fail once,
/// transient 408/429/5xx retry, <c>Retry-After</c> overrides backoff, and caller
/// cancellation is never retried.
/// </summary>
public class HttpJsonFetcherTests
{
    private static readonly ILogger Logger = LogManager.CreateNullLogger();

    [Fact]
    public async Task PermanentClientError_IsNotRetried()
    {
        var handler = new QueueHandler(Canned.Status(HttpStatusCode.BadRequest));
        using var http = new HttpClient(handler);
        var fetcher = new HttpJsonFetcher(http, Logger, _ => TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<HttpStatusException>(() => fetcher.GetAsync("https://example.test/x", default));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task TransientServerError_RetriesThreeTimesThenThrowsStatus()
    {
        var handler = new QueueHandler(
            Canned.Status(HttpStatusCode.InternalServerError),
            Canned.Status(HttpStatusCode.InternalServerError),
            Canned.Status(HttpStatusCode.InternalServerError));
        using var http = new HttpClient(handler);
        var fetcher = new HttpJsonFetcher(http, Logger, _ => TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<HttpStatusException>(() => fetcher.GetAsync("https://example.test/x", default));

        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task RequestTimeout_IsRetried()
    {
        var handler = new QueueHandler(Canned.Status(HttpStatusCode.RequestTimeout), Canned.Ok);
        using var http = new HttpClient(handler);
        var fetcher = new HttpJsonFetcher(http, Logger, _ => TimeSpan.Zero);

        using var document = await fetcher.GetAsync("https://example.test/x", default);

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task TooManyRequests_HonorsRetryAfterDelta()
    {
        var handler = new QueueHandler(
            Canned.Status(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(7)),
            Canned.Ok);
        using var http = new HttpClient(handler);
        var delays = new List<TimeSpan>();
        var fetcher = new HttpJsonFetcher(
            http,
            Logger,
            _ => TimeSpan.Zero,
            (wait, _) =>
            {
                delays.Add(wait);
                return Task.CompletedTask;
            });

        using var document = await fetcher.GetAsync("https://example.test/x", default);

        Assert.Equal(new[] { TimeSpan.FromSeconds(7) }, delays);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task TooManyRequests_HonorsRetryAfterDate()
    {
        var handler = new QueueHandler(
            Canned.Status(HttpStatusCode.TooManyRequests, retryAfterDate: DateTimeOffset.UtcNow.AddMinutes(-1)),
            Canned.Ok);
        using var http = new HttpClient(handler);
        var delays = new List<TimeSpan>();
        var fetcher = new HttpJsonFetcher(
            http,
            Logger,
            _ => TimeSpan.FromSeconds(9),
            (wait, _) =>
            {
                delays.Add(wait);
                return Task.CompletedTask;
            });

        using var document = await fetcher.GetAsync("https://example.test/x", default);

        Assert.Equal(new[] { TimeSpan.Zero }, delays);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ServerErrorWithoutRetryAfter_UsesBackoff()
    {
        var handler = new QueueHandler(Canned.Status(HttpStatusCode.InternalServerError), Canned.Ok);
        using var http = new HttpClient(handler);
        var delays = new List<TimeSpan>();
        var fetcher = new HttpJsonFetcher(
            http,
            Logger,
            _ => TimeSpan.FromSeconds(5),
            (wait, _) =>
            {
                delays.Add(wait);
                return Task.CompletedTask;
            });

        using var document = await fetcher.GetAsync("https://example.test/x", default);

        Assert.Equal(new[] { TimeSpan.FromSeconds(5) }, delays);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task MalformedJson_IsRetried()
    {
        var handler = new QueueHandler(Canned.Json(HttpStatusCode.OK, "not json"), Canned.Ok);
        using var http = new HttpClient(handler);
        var fetcher = new HttpJsonFetcher(http, Logger, _ => TimeSpan.Zero);

        using var document = await fetcher.GetAsync("https://example.test/x", default);

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task CallerCancellation_IsNotRetried()
    {
        var handler = new BlockingHandler();
        using var http = new HttpClient(handler);
        var fetcher = new HttpJsonFetcher(http, Logger, _ => TimeSpan.Zero);
        using var cancellation = new CancellationTokenSource();

        var pending = fetcher.GetAsync("https://example.test/x", cancellation.Token);
        await handler.Started.Task;
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, handler.Calls);
    }

    private sealed record CannedResponse(
        HttpStatusCode Status,
        TimeSpan? RetryAfter = null,
        DateTimeOffset? RetryAfterDate = null,
        string Json = "{}");

    private static class Canned
    {
        public static readonly CannedResponse Ok = new(HttpStatusCode.OK);

        public static CannedResponse Status(
            HttpStatusCode status,
            TimeSpan? retryAfter = null,
            DateTimeOffset? retryAfterDate = null)
            => new(status, retryAfter, retryAfterDate);

        public static CannedResponse Json(HttpStatusCode status, string json) => new(status, Json: json);
    }

    private sealed class QueueHandler : HttpMessageHandler
    {
        private readonly Queue<CannedResponse> _responses;

        public QueueHandler(params CannedResponse[] responses) => _responses = new Queue<CannedResponse>(responses);

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var next = _responses.TryDequeue(out var canned) ? canned : Canned.Ok;
            var response = new HttpResponseMessage(next.Status)
            {
                Content = new StringContent(next.Json, Encoding.UTF8, "application/json"),
            };

            if (next.RetryAfter is { } delta)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(delta);
            }
            else if (next.RetryAfterDate is { } date)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(date);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
