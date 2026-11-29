using System.Text.Json;
using NLog;

namespace EconData.Core.Extraction;

/// <summary>Shared JSON GET with bounded retries for the keyed HTTP providers.</summary>
internal sealed class HttpJsonFetcher
{
    private const int MaxRetries = 3;

    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly Func<int, TimeSpan> _retryDelay;

    public HttpJsonFetcher(HttpClient httpClient, ILogger logger, Func<int, TimeSpan>? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(logger);
        _httpClient = httpClient;
        _logger = logger;
        _retryDelay = retryDelay ?? (attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)));
    }

    public async Task<JsonDocument> GetAsync(string requestUri, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await FetchOnceAsync(requestUri, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _logger.Warn("Request attempt {Attempt}/{Max} failed for {Url}: {Message}", attempt, MaxRetries, requestUri, ex.Message);
                if (attempt == MaxRetries)
                {
                    throw;
                }

                await Task.Delay(_retryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<JsonDocument> FetchOnceAsync(string requestUri, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(new Uri(requestUri), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
