namespace EconData.Web.Services;

/// <summary>
/// Decides whether a request deserves an INFO line. Static assets and the Runner's
/// hot polling endpoints would otherwise dominate the HTTP log.
/// </summary>
public static class HttpLogFilter
{
    private static readonly string[] NoisyPrefixes =
    {
        "/vendor",
        "/js",
        "/_framework",
        "/_content",
        "/api/jobs",
    };

    private static readonly string[] StaticExtensions =
    {
        ".css",
        ".js",
        ".map",
        ".png",
        ".ico",
        ".svg",
        ".woff",
        ".woff2",
    };

    /// <summary>Errors are always logged, even on otherwise-noisy paths.</summary>
    public static bool ShouldLog(PathString path, int statusCode)
        => statusCode >= 400 || ShouldLog(path);

    public static bool ShouldLog(PathString path)
    {
        var value = path.Value;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        foreach (var prefix in NoisyPrefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var extension in StaticExtensions)
        {
            if (value.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
