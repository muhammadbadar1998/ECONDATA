using System.Net;
using EconData.Web.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EconData.Web.Tests;

public class HttpErrorLoggingTests : IClassFixture<WebAppFixture>
{
    private readonly WebAppFixture _fixture;

    public HttpErrorLoggingTests(WebAppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task ErrorOnFilteredPath_IsLogged()
    {
        var path = "/js/definitely-missing-" + Guid.NewGuid().ToString("N") + ".js";

        var response = await _fixture.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var sink = _fixture.Services.GetRequiredService<InMemoryLogSink>();
        Assert.Contains(sink.Snapshot(0), entry =>
            entry.Message.Contains("-> 404", StringComparison.Ordinal)
            && entry.Message.Contains(path, StringComparison.Ordinal));
    }
}
