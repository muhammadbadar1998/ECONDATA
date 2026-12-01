using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Web.Services;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Web.Tests;

public class PipelineJobExecutorCheckTests : IDisposable
{
    private static readonly string[] Suffixes = { "", "-wal", "-shm" };
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly ILogger _logger = LogManager.CreateNullLogger();
    private readonly string _schemaPath = Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql");

    public PipelineJobExecutorCheckTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "econdata-webcheck-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new SqliteConnectionFactory(_dbPath);
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        foreach (var suffix in Suffixes)
        {
            var path = _dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        GC.SuppressFinalize(this);
    }

    private PipelineJobExecutor Create(Func<(bool Ok, string Message)>? verifySchema = null)
    {
        var vecPath = Path.Combine(TestPaths.RepoRoot, "native", "sqlite-vec", "linux-x64", "vec0.so");
        return new PipelineJobExecutor(
            _factory,
            new SchemaInitializer(_factory, _logger),
            MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")),
            EntitySeed.Load(TestPaths.ConfigFile("entities.json")),
            new FakeSource(),
            StubEmbedder.Zero(),
            new VectorStore(_factory, vecPath, _logger),
            _schemaPath,
            _logger,
            verifySchema: verifySchema);
    }

    private static readonly JobRequest CheckRequest = new(JobKind.Check, null, false, false);

    [Fact]
    public async Task CheckSucceedsOnInitializedDatabase()
    {
        Assert.True(new SchemaInitializer(_factory, _logger).Initialize(_schemaPath));

        var result = await Create().ExecuteAsync(CheckRequest, new Progress<JobProgressUpdate>(), CancellationToken.None);

        Assert.Contains("passed", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CheckFailsWhenDatabaseMissing()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Create().ExecuteAsync(CheckRequest, new Progress<JobProgressUpdate>(), CancellationToken.None));

        Assert.Contains("not found", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(_dbPath), "check must not create the database");
    }

    [Fact]
    public async Task CheckFailsWhenDatabaseCorrupt()
    {
        File.WriteAllText(_dbPath, "garbage-not-sqlite");

        await Assert.ThrowsAnyAsync<Exception>(
            () => Create().ExecuteAsync(CheckRequest, new Progress<JobProgressUpdate>(), CancellationToken.None));

        Assert.Equal("garbage-not-sqlite", File.ReadAllText(_dbPath));
    }

    [Fact]
    public async Task CheckReportsUnexpectedVerifierFailure()
    {
        var progress = new RecordingProgress();
        var executor = Create(() => throw new IOException("disk vanished"));

        var ex = await Assert.ThrowsAsync<IOException>(
            () => executor.ExecuteAsync(CheckRequest, progress, CancellationToken.None));

        Assert.Equal("disk vanished", ex.Message);
        Assert.Contains(progress.Items, item => item.Message.Contains("disk vanished", StringComparison.Ordinal));
    }

    private sealed class RecordingProgress : IProgress<JobProgressUpdate>
    {
        public List<JobProgressUpdate> Items { get; } = new();

        public void Report(JobProgressUpdate value) => Items.Add(value);
    }
}
