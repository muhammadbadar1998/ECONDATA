using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using NLog;

namespace EconData.Core.Extraction;

/// <summary>
/// Shared JSON GET for the keyed HTTP providers. Retries only transient failures
/// (408/429/5xx, network errors, timeouts, malformed JSON), honors <c>Retry-After</c>,
/// and lets permanent 4xx failures and caller cancellation propagate immediately.
/// </summary>
internal sealed class HttpJsonFetcher
{
    private const int MaxRetries = 3;

    private static readonly Regex SecretQuery = new(
        @"(?i)(api_key|apikey|c)=([^&]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly Func<int, TimeSpan> _retryDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public HttpJsonFetcher(
        HttpClient httpClient,
        ILogger logger,
        Func<int, TimeSpan>? retryDelay = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(logger);
        _httpClient = httpClient;
        _logger = logger;
        _retryDelay = retryDelay ?? (attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)));
        _delay = delay ?? ((wait, token) => Task.Delay(wait, token));
    }

    public async Task<JsonDocument> GetAsync(string requestUri, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await FetchOnceAsync(requestUri, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpStatusException ex) when (ex.StatusCode is { } status && !IsTransient(status))
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _logger.Warn("Request attempt {Attempt}/{Max} failed for {Url}: {Message}", attempt, MaxRetries, Redact(requestUri), ex.Message);
                if (attempt == MaxRetries)
                {
                    throw;
                }

                var wait = ex is HttpStatusException { RetryAfter: { } retryAfter } ? retryAfter : _retryDelay(attempt);
                await _delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransient(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            || (int)statusCode >= 500;

    private static TimeSpan? RetryAfterFrom(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return TimeSpan.FromTicks(Math.Max(0, delta.Ticks));
        }

        var date = retryAfter.Date ?? DateTimeOffset.UtcNow;
        return TimeSpan.FromTicks(Math.Max(0, (date - DateTimeOffset.UtcNow).Ticks));
    }

    private static string Redact(string requestUri) => SecretQuery.Replace(requestUri, "$1=***");

    private async Task<JsonDocument> FetchOnceAsync(string requestUri, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(new Uri(requestUri), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpStatusException(response.StatusCode, RetryAfterFrom(response));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
