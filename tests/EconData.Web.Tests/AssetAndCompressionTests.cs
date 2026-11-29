using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace EconData.Web.Tests;

public class AssetAndCompressionTests : IClassFixture<WebAppFixture>
{
    private readonly HttpClient _client;

    public AssetAndCompressionTests(WebAppFixture fixture)
    {
        _client = fixture.Client;
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/data")]
    [InlineData("/metrics")]
    [InlineData("/entities")]
    [InlineData("/chat")]
    [InlineData("/lake")]
    [InlineData("/runs")]
    [InlineData("/runner")]
    public async Task NonBuilderPages_DoNotReferenceDashboardScripts(string route)
    {
        var html = await _client.GetStringAsync(route);

        Assert.False(HasScriptTagFor(html, "echarts"), "echarts script tag rendered outside Builder");
        Assert.False(HasScriptTagFor(html, "gridstack"), "gridstack script tag rendered outside Builder");
    }

    private static bool HasScriptTagFor(string html, string needle)
    {
        foreach (Match match in Regex.Matches(html, "<script[^>]*>", RegexOptions.IgnoreCase))
        {
            if (match.Value.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public async Task Builder_ReferencesDashboardAssetsForLazyLoad()
    {
        var html = await _client.GetStringAsync("/builder");

        Assert.Contains("dashboard-assets", html, StringComparison.Ordinal);
        Assert.Contains("echarts.min.js", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("gridstack-all.js", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Api_CompressesJsonForBrotliClients()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/overview");
        request.Headers.AcceptEncoding.ParseAdd("br");

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("br", response.Content.Headers.ContentEncoding, StringComparer.OrdinalIgnoreCase);
    }
}
