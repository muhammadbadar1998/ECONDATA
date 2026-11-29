using EconData.Core.Catalog;
using EconData.Core.Data;
using EconData.Core.Lake;
using NLog;

namespace EconData.Tests;

/// <summary>
/// The typed coverage reader returns the same series summaries from SQLite and gold, keeps
/// recent points bounded, and refuses to treat a schema-only gold file as empty coverage.
/// </summary>
public class CoverageReaderTests : IClassFixture<AnalyticsParityFixture>
{
    private readonly AnalyticsParityFixture _fixture;

    public CoverageReaderTests(AnalyticsParityFixture fixture)
    {
        _fixture = fixture;
    }

    private static string Key(CoverageRow row)
        => string.Join('|', row.EntityCode, row.MetricCode, row.ObsCount, row.MinYear, row.MaxYear,
            row.LatestVal, row.LatestYear, row.MinVal, row.MinValYear, row.MaxVal, row.MaxValYear);

    [Fact]
    public void SqliteAndGoldReturnTheSameCoverage()
    {
        var sqlite = new CoverageReader(_fixture.Factory).Read(5);
        var gold = new CoverageReader(_fixture.Factory, _fixture.GoldTier).Read(5);

        Assert.NotEmpty(sqlite);
        Assert.Equal(sqlite.Select(Key), gold.Select(Key));
        Assert.All(sqlite, row => Assert.True(row.RecentPoints.Count <= 5));
        Assert.Contains(sqlite, row => row.RecentPoints.Count == 3);
    }

    [Fact]
    public void SchemaOnlyGoldWithEmptySqliteThrows()
    {
        using var store = new TempStore();
        var factory = new SqliteConnectionFactory(store.DatabasePath);
        var logger = LogManager.CreateNullLogger();
        try
        {
            Assert.True(new SchemaInitializer(factory, logger).Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql")));
            var gold = new GoldTier(store.PathFor("empty.duckdb"), Path.Combine(TestPaths.RepoRoot, "sql", "duckdb", "schema.sql"), logger);
            gold.EnsureSchema();

            var reader = new CoverageReader(factory, gold);

            var exception = Assert.Throws<InvalidOperationException>(() => reader.Read(5));
            Assert.Contains("Gold exists but is not ready", exception.Message);
        }
        finally
        {
            (logger as IDisposable)?.Dispose();
        }
    }
}
