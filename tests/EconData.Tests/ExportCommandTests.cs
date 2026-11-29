using EconData.Cli;
using EconData.Core.Analytics;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Extraction;
using Xunit;

namespace EconData.Tests;

/// <summary>
/// Exercises the <c>export</c> command through the real dispatch and the real CSV
/// formatter against a hermetic SQLite database seeded by the pipeline.
/// </summary>
public class ExportCommandTests : IDisposable
{
    private readonly string _dir;
    private readonly string _outputDir;
    private readonly string _dbPath;

    public ExportCommandTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-export-" + Guid.NewGuid().ToString("N"));
        _outputDir = Path.Combine(_dir, "output");
        _dbPath = Path.Combine(_dir, "econdata.db");
        Directory.CreateDirectory(_outputDir);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Export_ExplicitPath_WritesHeaderAndRawRows()
    {
        Assert.Equal(0, await SeedAsync());
        var target = Path.Combine(_dir, "usa_gdp.csv");

        var exit = await Run(Paths("export", "--entity", "USA", "--metric", "gdp_usd", "--to", target), out var output, out var error);

        Assert.True(exit == 0, error.ToString());
        Assert.True(File.Exists(target));
        var lines = File.ReadAllLines(target);
        Assert.Equal(SeriesPointCsv.Header, lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("USA,gdp_usd,2022-01-01,100,", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(",raw", lines[1], StringComparison.Ordinal);
        Assert.Contains("Exported 3 points", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_DefaultPath_WritesUnderConfiguredOutputDir()
    {
        Assert.Equal(0, await SeedAsync());

        var exit = await Run(Paths("export", "--entity", "USA", "--metric", "gdp_usd"), out _, out var error);

        Assert.True(exit == 0, error.ToString());
        Assert.True(File.Exists(Path.Combine(_outputDir, "exports", "gdp_usd_USA.csv")));
    }

    [Fact]
    public async Task Export_StdoutSentinel_WritesCsvToOutput()
    {
        Assert.Equal(0, await SeedAsync());

        var exit = await Run(Paths("export", "--entity", "USA", "--metric", "gdp_usd", "--to", "-"), out var output, out var error);

        Assert.True(exit == 0, error.ToString());
        Assert.False(File.Exists(Path.Combine(_outputDir, "-")));
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(SeriesPointCsv.Header, lines[0]);
        Assert.Equal(4, lines.Length);
    }

    [Theory]
    [InlineData("export", "--metric", "gdp_usd")]
    [InlineData("export", "--entity", "USA")]
    public async Task Export_MissingRequiredFlag_IsUsageError(params string[] args)
    {
        var exit = await Run(Paths(args), out _, out var error);

        Assert.Equal(2, exit);
        Assert.Contains("Usage: export", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_NoData_ReturnsOneAndWritesNothing()
    {
        Assert.Equal(0, await SeedAsync());
        var target = Path.Combine(_dir, "none.csv");

        var exit = await Run(Paths("export", "--entity", "NOPE", "--metric", "gdp_usd", "--to", target), out _, out var error);

        Assert.Equal(1, exit);
        Assert.Contains("No observations", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task Export_IncludeDerived_ControlsDerivedRows()
    {
        Assert.Equal(0, await SeedAsync());
        InsertDerivedObservation();

        var raw = await Run(Paths("export", "--entity", "USA", "--metric", "gdp_usd", "--to", "-"), out var rawOutput, out _);
        var all = await Run(Paths("export", "--entity", "USA", "--metric", "gdp_usd", "--to", "-", "--include-derived"), out var allOutput, out _);

        Assert.Equal(0, raw);
        Assert.Equal(0, all);
        Assert.Equal(4, rawOutput.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        var allRows = allOutput.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, allRows.Length);
        Assert.Contains(allRows, row => row.EndsWith(",derived", StringComparison.Ordinal));
    }

    [Fact]
    public void CsvFormatter_QuotesCommasQuotesAndNewlines()
    {
        var point = new SeriesPoint("USA", "gdp_usd", "2022-01-01", 100, "a,b\"c\nd", null);

        var csv = SeriesPointCsv.Format(new[] { point });

        Assert.Equal($"{SeriesPointCsv.Header}\nUSA,gdp_usd,2022-01-01,100,\"a,b\"\"c\nd\",,raw\n", csv);
    }

    private async Task<int> SeedAsync()
        => await Run(
            Paths("extract", "--metrics", "gdp_usd", "--db"),
            out _,
            out _,
            new CliOverrides(Source: new FakeSource()));

    private void InsertDerivedObservation()
    {
        var factory = new SqliteConnectionFactory(_dbPath);
        using var connection = factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_derived_observations
                (metric_id, entity_id, start_date, end_date, val, unit, aggregation_method, member_count, covered_count)
            SELECT m.metric_id, e.entity_id, '2025-01-01', '2025-12-31', 400, 'USD', 'sum', 1, 1
            FROM dbe_metrics m, dbe_entities e
            WHERE m.metric_code = 'gdp_usd' AND e.entity_code = 'USA';
            """;
        command.ExecuteNonQuery();
    }

    private Task<int> Run(string[] args, out StringWriter output, out StringWriter error, CliOverrides? overrides = null)
    {
        output = new StringWriter();
        error = new StringWriter();
        return Program.RunAsync(args, TestPaths.RepoRoot, output, error, overrides: overrides);
    }

    private string[] Paths(params string[] args)
    {
        var list = new List<string>(args)
        {
            "--db-path", _dbPath,
            "--output-dir", _outputDir,
            "--lake-dir", Path.Combine(_outputDir, "lake"),
        };
        return list.ToArray();
    }

    private sealed class FakeSource : ISeriesSource
    {
        public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
            string metricCode,
            MetricsCatalog catalog,
            int limit = 1000,
            CancellationToken cancellationToken = default)
        {
            var series = new RawSeries(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2022", "2023", "2024" },
                new[] { "100", "200", "300" },
                "United States");
            return Task.FromResult<IReadOnlyList<RawSeries>>(new[] { series });
        }
    }
}
