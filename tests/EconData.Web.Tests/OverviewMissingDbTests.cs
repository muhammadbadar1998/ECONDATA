using System.Net;
using EconData.Core.Data;
using EconData.Core.Lake;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NLog;
using Xunit;

namespace EconData.Web.Tests;

public class OverviewMissingDbTests
{
    [Fact]
    public async Task GetOverview_MissingDatabase_Returns503AndDoesNotCreateFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-missing-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                {
                    services.RemoveAll<SqliteConnectionFactory>();
                    services.AddSingleton(new SqliteConnectionFactory(path));
                    services.RemoveAll<GoldTier>();
                    services.AddSingleton(new GoldTier(
                        Path.Combine(Path.GetTempPath(), "econdata-missing-gold-" + Guid.NewGuid().ToString("N"), "econdata.duckdb"),
                        Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                        LogManager.CreateNullLogger()));
                }));

            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/overview");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.False(File.Exists(path), "request should not create an empty database file");

            var correlation = await client.GetAsync("/api/analytics/correlation?metricA=gdp_usd&metricB=gdp_usd&period=2024-01-01");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, correlation.StatusCode);

            var growth = await client.GetAsync("/api/analytics/growth?metric=gdp_usd&entity=USA");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, growth.StatusCode);

            var export = await client.GetAsync("/api/series/export?entity=USA&metric=gdp_usd");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, export.StatusCode);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(path + suffix))
                {
                    File.Delete(path + suffix);
                }
            }
        }
    }
}
