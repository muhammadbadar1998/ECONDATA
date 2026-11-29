using System.Net;
using EconData.Core.Analytics;
using EconData.Core.Data;
using EconData.Core.Lake;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NLog;
using Xunit;

namespace EconData.Web.Tests;

public class ApiExportTests : IClassFixture<WebAppFixture>
{
    private readonly HttpClient _client;

    public ApiExportTests(WebAppFixture fixture)
    {
        _client = fixture.Client;
    }

    [Fact]
    public async Task GetExport_UsaGdpUsd_ReturnsCsvWithHeaderAndRows()
    {
        var response = await _client.GetAsync("/api/export/series?entity=USA&metric=gdp_usd");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        var lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(SeriesPointCsv.Header, lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("USA,gdp_usd,2022-01-01,100,", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("USA,gdp_usd,2024-01-01,300,", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetExport_UnknownEntity_ReturnsHeaderOnlyCsv()
    {
        var response = await _client.GetAsync("/api/export/series?entity=NOPE&metric=gdp_usd");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal($"{SeriesPointCsv.Header}\n", body);
    }

    [Fact]
    public async Task GetExport_MissingDatabase_Returns503AndDoesNotCreateFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-export-missing-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                {
                    services.RemoveAll<SqliteConnectionFactory>();
                    services.AddSingleton(new SqliteConnectionFactory(path));
                    services.RemoveAll<GoldTier>();
                    services.AddSingleton(new GoldTier(
                        Path.Combine(Path.GetTempPath(), "econdata-export-missing-gold-" + Guid.NewGuid().ToString("N"), "econdata.duckdb"),
                        Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"),
                        LogManager.CreateNullLogger()));
                }));

            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/export/series?entity=USA&metric=gdp_usd");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.False(File.Exists(path), "request should not create an empty database file");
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
