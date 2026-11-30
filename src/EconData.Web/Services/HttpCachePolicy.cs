using Microsoft.AspNetCore.Http;

namespace EconData.Web.Services;

/// <summary>Interprets the request Cache-Control header for optional read-model bypass.</summary>
public static class HttpCachePolicy
{
    public static bool IsNoCache(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Headers.CacheControl.ToString().Contains("no-cache", StringComparison.OrdinalIgnoreCase);
    }
}
