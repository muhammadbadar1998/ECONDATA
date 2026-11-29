using System.Net;
using EconData.Core.Data;
using EconData.Core.Lake;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog;
using Xunit;

namespace EconData.Web.Tests;

/// <summary>
/// First-run contract: every page must render even when neither store exists. The
/// API may answer 503, but a page fetch failure must not fault the component tree.
/// </summary>
public class MissingDatabasePagesTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/runner")]
    [InlineData("/data")]
    [InlineData("/metrics")]
    [InlineData("/entities")]
    [InlineData("/chat")]
    [InlineData("/lake")]
    [InlineData("/runs")]
    [InlineData("/builder")]
    public async Task EveryPage_RendersWithMissingStores(string route)
    {
        var dir = Path.Combine(Path.GetTempPath(), "econdata-nodb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "absent.db");
        try
        {
            using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                {
                    services.RemoveAll<SqliteConnectionFactory>();
                    services.AddSingleton(new SqliteConnectionFactory(dbPath));
                    services.RemoveAll<GoldTier>();
                    services.AddSingleton(new GoldTier(
                        Path.Combine(dir, "lake", "econdata.duckdb"),
                        Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                        new LoggerConfiguration().CreateLogger()));
                }));

            using var client = factory.CreateClient();
            var response = await client.GetAsync(route);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
