using System.Net.Security;

namespace EconData.Core.Net;

/// <summary>
/// Policy for the server-side client that calls the app's own API.
/// Loopback traffic never leaves the machine: bypass any configured proxy so a
/// corporate MITM cannot intercept it, and accept the local development certificate
/// that the browser already trusted. Non-loopback hosts keep normal validation.
/// </summary>
public static class LoopbackPolicy
{
    public static bool BypassProxy(Uri? requestUri) => requestUri?.IsLoopback == true;

    public static bool AcceptCertificate(Uri? requestUri, SslPolicyErrors errors)
        => errors == SslPolicyErrors.None || requestUri?.IsLoopback == true;
}
