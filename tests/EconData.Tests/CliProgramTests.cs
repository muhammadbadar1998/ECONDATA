using EconData.Cli;
using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

/// <summary>
/// Exercises the real command dispatch through the CLI seam: no network, no Ollama,
/// hermetic output paths. This is what makes Program.cs measurable at all.
/// </summary>
public class CliProgramTests : IDisposable
{
    private readonly string _dir;
    private readonly string _outputDir;
    private readonly string _dbPath;

    public CliProgramTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-cli-" + Guid.NewGuid().ToString("N"));
        _outputDir = Path.Combine(_dir, "output");
        _dbPath = Path.Combine(_dir, "econdata.db");
        Directory.CreateDirectory(_outputDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private Task<int> Run(
        string[] args,
        CliOverrides? overrides = null,
        TextReader? stdin = null,
        CancellationToken cancellationToken = default)
        => Program.RunAsync(
            args,
            TestPaths.RepoRoot,
            stdout: new StringWriter(),
            stderr: new StringWriter(),
            stdin: stdin,
            overrides: overrides,
            cancellationToken: cancellationToken);

    private Task<int> Run(
        string[] args,
        out StringWriter output,
        out StringWriter error,
        CliOverrides? overrides = null,
        CancellationToken cancellationToken = default)
    {
        output = new StringWriter();
        error = new StringWriter();
        return Program.RunAsync(args, TestPaths.RepoRoot, output, error, overrides: overrides, cancellationToken: cancellationToken);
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

    [Fact]
    public async Task NoArgs_PrintsUsageAndReturnsOne()
    {
        var exit = await Run(Array.Empty<string>(), out var output, out var error);

        Assert.Equal(1, exit);
        Assert.Contains("econdata <command>", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Fact]
    public async Task Usage_ListsEveryShippedCommandAndLakeSubcommand()
    {
        var exit = await Run(new[] { "not-a-command" }, out var output, out _);

        Assert.Equal(1, exit);
        var text = output.ToString();
        foreach (var command in new[] { "init-db", "check-db", "backup", "doctor", "extract", "lake", "vectorize", "chat" })
        {
            Assert.Contains(command, text, StringComparison.Ordinal);
        }

        foreach (var subcommand in new[] { "init", "status", "build-gold", "rebuild", "import-from-sqlite" })
        {
            Assert.Contains(subcommand, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task UnknownCommand_ReportsAndReturnsOne()
    {
        var exit = await Run(new[] { "nope" }, out var output, out var error);

        Assert.Equal(1, exit);
        Assert.Contains("Unknown command: nope", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("econdata <command>", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitDb_ThenCheckDb_Succeeds()
    {
        Assert.Equal(0, await Run(Paths("init-db")));
        Assert.True(File.Exists(_dbPath));

        var exit = await Run(Paths("check-db"), out var output, out _);

        Assert.Equal(0, exit);
        Assert.Contains("Database OK", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckDb_MissingDatabase_FailsWithoutCreatingOne()
    {
        var missing = Path.Combine(_dir, "missing.db");

        var exit = await Program.RunAsync(
            new[] { "check-db", "--db-path", missing, "--output-dir", _outputDir },
            TestPaths.RepoRoot,
            new StringWriter(),
            new StringWriter());

        Assert.Equal(1, exit);
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public async Task Backup_RequiresDestinationAndWritesASnapshot()
    {
        Assert.Equal(0, await Run(Paths("init-db")));

        var missing = await Run(Paths("backup"), out _, out var missingError);
        Assert.Equal(2, missing);
        Assert.Contains("--to is required", missingError.ToString(), StringComparison.Ordinal);

        var target = Path.Combine(_dir, "backup.db");
        var exit = await Run(Paths("backup", "--to", target), out var output, out _);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(target));
        Assert.Contains("Backup written", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backup_MissingSource_ReportsPath()
    {
        var exit = await Run(Paths("backup", "--to", Path.Combine(_dir, "x.db")), out _, out var error);

        Assert.Equal(1, exit);
        Assert.Contains("Database not found", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extract_MissingMetricsValue_IsUsageError()
    {
        var exit = await Run(Paths("extract", "--metrics"), out _, out var error);

        Assert.Equal(2, exit);
        Assert.Contains("--metrics requires a value", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidOptions_ExitTwoWithoutWrites()
    {
        var unknown = await Run(Paths("lake", "--bogus"), out _, out var unknownError);
        Assert.Equal(2, unknown);
        Assert.Contains("Unknown option --bogus", unknownError.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(_dbPath));

        var duplicate = await Run(Paths("extract", "--metrics", "gdp_usd", "--metrics", "population", "--db"), out _, out var duplicateError);
        Assert.Equal(2, duplicate);
        Assert.Contains("more than once", duplicateError.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(_dbPath));

        var separator = await Run(Paths("lake", "--", "import-from-sqlite"), out _, out var separatorError);
        Assert.Equal(2, separator);
        Assert.Contains("Unexpected '--'", separatorError.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extract_UnknownMetric_ReturnsOne()
    {
        var exit = await Run(Paths("extract", "--metrics", "does_not_exist"), out var output, out _);

        Assert.Equal(1, exit);
        Assert.Contains("No valid metric codes", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extraction complete", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extract_Failure_PrintsCompletionOnlyOnSuccess()
    {
        var exit = await Run(
            Paths("extract", "--metrics", "gdp_usd", "--db"),
            out var output,
            out var error,
            new CliOverrides(Source: new FailingSource()));

        Assert.Equal(1, exit);
        Assert.DoesNotContain("Extraction complete", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Failed metrics", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extract_WithDb_WritesObservationsThroughTheRealPipeline()
    {
        var exit = await Run(Paths("extract", "--metrics", "gdp_usd", "--db"), overrides: new CliOverrides(Source: new FakeSource()));

        Assert.Equal(0, exit);
        var factory = new SqliteConnectionFactory(_dbPath);
        using var connection = factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbe_observations";
        Assert.Equal(3, Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task LakeInit_ThenStatus_Succeeds()
    {
        Assert.Equal(0, await Run(Paths("lake", "init")));
        var lake = LakePaths.Resolve(TestPaths.RepoRoot, Path.Combine(_outputDir, "lake"));
        Assert.True(File.Exists(lake.GoldPath));

        var exit = await Run(Paths("lake", "status"), out var output, out _);

        Assert.Equal(0, exit);
        Assert.Contains("Lake:", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("gold", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LakeBuildGold_WithoutSilver_FailsAndLeavesNoGoldFile()
    {
        var exit = await Run(Paths("lake", "build-gold"), out _, out var error);

        Assert.Equal(1, exit);
        Assert.Contains("No silver partitions", error.ToString(), StringComparison.Ordinal);
        var lake = LakePaths.Resolve(TestPaths.RepoRoot, Path.Combine(_outputDir, "lake"));
        Assert.False(File.Exists(lake.GoldPath));
    }

    [Fact]
    public async Task ExtractSilver_ThenBuildGold_ThenStatus()
    {
        var extract = await Run(
            Paths("extract", "--metrics", "gdp_usd", "--silver"),
            out _,
            out _,
            new CliOverrides(Source: new FakeSource()));
        Assert.Equal(0, extract);

        var build = await Run(Paths("lake", "build-gold"), out var buildOutput, out var buildError);
        Assert.True(build == 0, buildError.ToString());
        Assert.Contains("Gold reconciled", buildOutput.ToString(), StringComparison.Ordinal);

        var status = await Run(Paths("lake", "status"), out var statusOutput, out _);
        Assert.Equal(0, status);
        Assert.Contains("gdp_usd", statusOutput.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFromSqlite_DryRun_ReportsAndWritesNothing()
    {
        Assert.Equal(0, await Run(Paths("init-db")));

        var exit = await Run(Paths("lake", "import-from-sqlite", "--dry-run"), out var output, out var error);

        Assert.Equal(0, exit);
        Assert.Contains("dry run: nothing written", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
        var lake = LakePaths.Resolve(TestPaths.RepoRoot, Path.Combine(_outputDir, "lake"));
        Assert.False(File.Exists(lake.GoldPath));
    }

    [Fact]
    public async Task LakeUnknownSubcommand_ReturnsOne()
    {
        var exit = await Run(Paths("lake", "nope"), out var output, out _);

        Assert.Equal(1, exit);
        Assert.Contains("Usage: lake", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Main_EntryPointDispatchesAndReturnsExitCode()
    {
        Assert.Equal(1, await Program.Main(new[] { "definitely-not-a-command" }));
    }

    [Fact]
    public async Task InitDb_WithMissingVectorExtension_WarnsAndSucceeds()
    {
        var exit = await Run(Paths("init-db", "--vec", Path.Combine(_dir, "missing.so")));

        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task Extract_CommaSeparatedMetrics_ResolvesKnownCodes()
    {
        var exit = await Run(
            Paths("extract", "--metrics", "gdp_usd,population", "--db"),
            overrides: new CliOverrides(Source: new FakeSource()));

        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task Extract_FailingSource_ReturnsOneAndReportsMetric()
    {
        var exit = await Run(
            Paths("extract", "--metrics", "gdp_usd", "--db"),
            out _,
            out var error,
            new CliOverrides(Source: new FailingSource()));

        Assert.Equal(1, exit);
        Assert.Contains("Failed metrics", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_WithInjectedProbes_ReportsSummary()
    {
        var exit = await Run(
            Paths("doctor"),
            out var output,
            out _,
            new CliOverrides(Embedder: new StubEmbedder(), Llm: new StubChatModel()));

        Assert.Equal(0, exit);
        Assert.Contains("Summary:", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_WithDroppedSnapshotView_ReturnsNonZero()
    {
        Assert.Equal(0, await Run(Paths("init-db")));
        using (var connection = new SqliteConnection($"Data Source={_dbPath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP VIEW v_latest_metrics_snapshot;";
            command.ExecuteNonQuery();
        }

        var exit = await Run(Paths("doctor"));

        Assert.NotEqual(0, exit);
    }

    [Fact]
    public async Task Vectorize_WithFakeEmbedder_Completes()
    {
        var exit = await Run(
            Paths("vectorize"),
            out var output,
            out var error,
            new CliOverrides(Embedder: new StubEmbedder()));

        Assert.True(exit == 0, error.ToString());
        Assert.Contains("Vectorization complete", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Chat_WithInjectedModels_AnswersOneShotQuestion()
    {
        Assert.Equal(0, await Run(Paths("init-db")));

        var exit = await Run(
            Paths("chat", "--question", "what is GDP?"),
            out var output,
            out var error,
            new CliOverrides(Embedder: new StubEmbedder(), Llm: new StubChatModel()));

        Assert.True(exit == 0, error.ToString());
        Assert.Contains("answer", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backup_ToMissingDirectory_ReturnsOne()
    {
        var exit = await Run(Paths("backup", "--to", Path.Combine(_dir, "missing", "out.db")));

        Assert.Equal(1, exit);
    }

    [Fact]
    public async Task Extract_AllMetrics_ResolvesCatalog()
    {
        var exit = await Run(
            Paths("extract", "--metrics", "all", "--db"),
            overrides: new CliOverrides(Source: new FakeSource()));

        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task LakeBuildGold_UnknownSilverPartition_ReportsRebuildFailure()
    {
        var lakeDir = Path.Combine(_outputDir, "lake");
        var lake = new LakePaths(lakeDir);
        lake.EnsureDirectories();
        await new SilverTier(lake, LogManager.CreateNullLogger()).WriteAsync(
            "unknown_metric",
            new[]
            {
                new ObservationRecord(
                    "USA", "United States", new DateOnly(2020, 1, 1), new DateOnly(2020, 12, 31),
                    1, 1, "USD", "2020", DateTimeOffset.UtcNow),
            });

        var exit = await Run(Paths("lake", "build-gold"), out _, out var error);

        Assert.Equal(1, exit);
        Assert.False(string.IsNullOrWhiteSpace(error.ToString()));
    }

    [Fact]
    public async Task Vectorize_MissingExtension_WarnsAndReturnsOne()
    {
        var exit = await Run(
            Paths("vectorize", "--vec", Path.Combine(_dir, "missing.so")),
            out _,
            out _,
            new CliOverrides(Embedder: new StubEmbedder()));

        Assert.Equal(1, exit);
    }

    [Fact]
    public async Task ExtractDryRun_IsRejectedWithoutSideEffects()
    {
        var exit = await Run(
            Paths("extract", "--dry-run", "--metrics", "gdp_usd", "--db"),
            out _,
            out var error,
            new CliOverrides(Source: new FailingSource()));

        Assert.Equal(2, exit);
        Assert.Contains("--dry-run", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(_dbPath));
        var lakeDir = Path.Combine(_outputDir, "lake");
        Assert.False(Directory.Exists(lakeDir) && Directory.GetFiles(lakeDir, "*.parquet", SearchOption.AllDirectories).Length > 0);
    }

    [Fact]
    public async Task CancelledExtract_Returns130AndLeavesNoSilverPartition()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new BlockingSource();

        var pending = Run(
            Paths("extract", "--metrics", "gdp_usd", "--silver"),
            out _,
            out var error,
            overrides: new CliOverrides(Source: source),
            cancellationToken: cancellation.Token);

        await source.Started.Task;
        cancellation.Cancel();
        var exit = await pending;

        Assert.Equal(130, exit);
        Assert.Contains("cancelled", error.ToString(), StringComparison.OrdinalIgnoreCase);
        var silverDir = Path.Combine(_outputDir, "lake", "silver");
        Assert.False(Directory.Exists(silverDir) && Directory.GetFiles(silverDir, "*.parquet").Length > 0);
        Assert.False(Directory.Exists(silverDir) && Directory.GetFiles(silverDir, "*.tmp-*").Length > 0);
    }

    private sealed class BlockingSource : ISeriesSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
            string metricCode,
            MetricsCatalog catalog,
            int limit = 1000,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return Array.Empty<RawSeries>();
        }
    }

    private sealed class FailingSource : ISeriesSource
    {
        public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
            string metricCode,
            MetricsCatalog catalog,
            int limit = 1000,
            CancellationToken cancellationToken = default)
            => throw new HttpRequestException("offline");
    }

}
