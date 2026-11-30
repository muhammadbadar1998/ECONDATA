using EconData.Web.Services;
using Microsoft.AspNetCore.Http;

namespace EconData.Web.Tests;

public class HttpCachePolicyTests
{
    [Fact]
    public void NoCacheHeader_IsRecognized()
    {
        var context = new DefaultHttpContext();
        Assert.False(HttpCachePolicy.IsNoCache(context.Request));

        context.Request.Headers.CacheControl = "no-cache";
        Assert.True(HttpCachePolicy.IsNoCache(context.Request));
    }
}
