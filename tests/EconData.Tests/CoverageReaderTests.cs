using EconData.Core.Catalog;
using EconData.Core.Data;
using EconData.TestSupport;
using NLog;

namespace EconData.Tests;

/// <summary>
/// The typed coverage reader returns series summaries from SQLite and keeps the recent
/// points bounded.
/// </summary>
public sealed class CoverageReaderTests : IDisposable
{
    private readonly TempStore _store = new();
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task ReturnsCoverageWithBoundedRecentPoints()
    {
        var factory = await SeededPipeline.CreateAsync(
            _store,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            Path.GetDirectoryName(TestPaths.ConfigFile("metrics.json"))!,
            new[] { "gdp_usd" },
            _logger);

        var rows = new CoverageReader(factory).Read(5);

        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.True(row.RecentPoints.Count <= 5));
        Assert.Contains(rows, row => row.RecentPoints.Count == 3);
    }
}
