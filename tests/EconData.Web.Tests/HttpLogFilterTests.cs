using EconData.Web.Services;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace EconData.Web.Tests;

public class HttpLogFilterTests
{
    [Theory]
    [InlineData("/vendor/gridstack/gridstack-all.js", false)]
    [InlineData("/js/dashboard.js", false)]
    [InlineData("/_framework/blazor.web.js", false)]
    [InlineData("/_content/Package/file", false)]
    [InlineData("/api/jobs/current", false)]
    [InlineData("/api/jobs/job_1/log", false)]
    [InlineData("/site.css", false)]
    [InlineData("/logo.PNG", false)]
    [InlineData("/API/JOBS/current", false)]
    [InlineData("/api/overview", true)]
    [InlineData("/api/coverage", true)]
    [InlineData("/", true)]
    [InlineData("/runner", true)]
    public void ShouldLog_SkipsStaticAndHotJobRoutes(string path, bool expected)
    {
        Assert.Equal(expected, HttpLogFilter.ShouldLog(new PathString(path)));
    }

    [Fact]
    public void ShouldLog_EmptyPath_ReturnsTrue()
    {
        Assert.True(HttpLogFilter.ShouldLog(default));
    }

    [Fact]
    public void ErrorStatus_IsLoggedEvenOnNoisyPaths()
    {
        Assert.True(HttpLogFilter.ShouldLog(new PathString("/api/jobs/current"), 500));
        Assert.True(HttpLogFilter.ShouldLog(new PathString("/js/dashboard.js"), 404));
        Assert.False(HttpLogFilter.ShouldLog(new PathString("/api/jobs/current"), 200));
        Assert.True(HttpLogFilter.ShouldLog(new PathString("/api/overview"), 200));
    }
}
