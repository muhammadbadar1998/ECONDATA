using System.Net;

namespace EconData.Core.Extraction;

/// <summary>
/// A non-success HTTP response. Derives from <see cref="HttpRequestException"/> so callers
/// that already handle request failures keep working, while exposing the status code and
/// any <c>Retry-After</c> hint so retry logic can separate transient from permanent errors.
/// </summary>
public sealed class HttpStatusException : HttpRequestException
{
    public HttpStatusException(HttpStatusCode statusCode, TimeSpan? retryAfter)
        : base($"HTTP {(int)statusCode} ({statusCode})", inner: null, statusCode)
    {
        RetryAfter = retryAfter;
    }

    public TimeSpan? RetryAfter { get; }
}
