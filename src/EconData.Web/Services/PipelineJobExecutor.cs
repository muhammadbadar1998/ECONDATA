using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using Microsoft.Data.Sqlite;
using Serilog;

namespace EconData.Web.Services;

public sealed class PipelineJobExecutor : IJobExecutor
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SchemaInitializer _schemaInitializer;
    private readonly MetricsCatalog _catalog;
    private readonly EntitySeed _seed;
    private readonly ISeriesSource _source;
    private readonly IEmbedder _embedder;
    private readonly VectorStore _vectorStore;
    private readonly string _schemaPath;
    private readonly Serilog.ILogger _logger;
    private readonly LakePaths? _lake;
    private readonly GoldTier? _gold;
    private readonly string? _goldSchemaPath;

    public PipelineJobExecutor(
        SqliteConnectionFactory factory,
        SchemaInitializer schemaInitializer,
        MetricsCatalog catalog,
        EntitySeed seed,
        ISeriesSource source,
        IEmbedder embedder,
        VectorStore vectorStore,
        string schemaPath,
        Serilog.ILogger logger,
        LakePaths? lake = null,
        GoldTier? gold = null,
        string? duckDbSchemaPath = null)
    {
        _factory = factory;
        _schemaInitializer = schemaInitializer;
        _catalog = catalog;
        _seed = seed;
        _source = source;
        _embedder = embedder;
        _vectorStore = vectorStore;
        _schemaPath = schemaPath;
        _logger = logger;
        _lake = lake;
        _gold = gold;
        _goldSchemaPath = duckDbSchemaPath;
    }

    public async Task<JobResult> ExecuteAsync(
        JobRequest request,
        IProgress<JobProgressUpdate> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return request.Kind switch
        {
            JobKind.Check => await CheckAsync(progress, cancellationToken).ConfigureAwait(false),
            JobKind.Init => await InitAsync(progress, cancellationToken).ConfigureAwait(false),
            JobKind.Extract => await ExtractAsyncWithAdapter(request, progress, cancellationToken).ConfigureAwait(false),
            JobKind.Vectorize => await VectorizeAsync(request, progress, cancellationToken).ConfigureAwait(false),
            JobKind.RunAll => await RunAllAsync(request, progress, cancellationToken).ConfigureAwait(false),
            JobKind.Rebuild => await RebuildAsync(progress, cancellationToken).ConfigureAwait(false),
            _ => new JobResult("Unknown job kind", Success: false)
        };
    }

    private Task<JobResult> CheckAsync(IProgress<JobProgressUpdate> progress, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgressUpdate("check", "Verifying database schema", 0, 1));
        try
        {
            var ok = _schemaInitializer.Verify(out var msg);
            if (!ok)
            {
                progress.Report(new JobProgressUpdate("check", $"Schema verification failed: {msg}", 1, 1));
                throw new InvalidOperationException(msg);
            }

            progress.Report(new JobProgressUpdate("check", "Schema verification passed", 1, 1));
            return Task.FromResult(new JobResult("Schema verification passed"));
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            progress.Report(new JobProgressUpdate("check", $"Schema verification failed: {ex.Message}", 1, 1));
            throw;
        }
    }

    private async Task<JobResult> InitAsync(IProgress<JobProgressUpdate> progress, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgressUpdate("init", "Initializing database", 0, 2));
        if (!_schemaInitializer.Initialize(_schemaPath))
        {
            throw new InvalidOperationException("Database schema initialization failed.");
        }
        progress.Report(new JobProgressUpdate("init", "Database schema initialized", 1, 2));
        try
        {
            _vectorStore.EnsureVectorTable();
            progress.Report(new JobProgressUpdate("init", "Vector table ensured", 2, 2));
            return new JobResult("Database initialized");
        }
        catch (Exception ex) when (ex is SqliteException or DllNotFoundException or BadImageFormatException)
        {
            _logger.Warning(ex, "Vector table setup failed; continuing without vector store features.");
            progress.Report(new JobProgressUpdate("init", "Vector table setup skipped (vec extension unavailable)", 2, 2));
            return new JobResult("Database initialized (vector store unavailable)");
        }
    }
    private IReadOnlyList<string> ResolveMetrics(JobRequest request)
    {
        if (request.Metrics is null || request.Metrics.Count == 0)
        {
            return _catalog.Codes;
        }
        return request.Metrics
            .Where(code => _catalog.Get(code) is not null)
            .ToList();
    }

    private async Task<JobResult> ExtractAsyncWithAdapter(JobRequest request, IProgress<JobProgressUpdate> progress, CancellationToken cancellationToken)
    {
        var metrics = ResolveMetrics(request);
        if (metrics.Count == 0)
        {
            return new JobResult("No valid metrics requested", Success: false);
        }
        var runner = new PipelineRunner(
            _catalog,
            _seed,
            _factory,
            _schemaPath,
            _source,
            _logger,
            lake: _lake);
        var adapter = new Progress<PipelineProgress>(p =>
        {
            progress.Report(new JobProgressUpdate(
                "extract",
                p.Kind == PipelineProgressKind.MetricCompleted || p.Kind == PipelineProgressKind.MetricStarted
                    ? $"Metric {p.MetricCode} ({p.Index}/{p.Total})"
                    : p.Kind.ToString(),
                p.Index,
                p.Total,
                p.MetricCode,
                p.Records,
                p.Upserted,
                p.ElapsedSeconds,
                p.Kind == PipelineProgressKind.MetricStarted ? "running" : "done"));
        });
        var tiers = request.Bronze || request.Silver || request.Gold
            ? new PipelineTiers(request.Bronze, request.Silver, request.Gold)
            : null;
        var summary = tiers is null
            ? await runner.RunAsync(metrics, request.LoadToDb, adapter, cancellationToken).ConfigureAwait(false)
            : await runner.RunAsync(metrics, request.LoadToDb, tiers, adapter, cancellationToken).ConfigureAwait(false);
        if (summary.FailedMetrics.Count > 0)
        {
            throw new InvalidOperationException($"Extraction failed for: {string.Join(", ", summary.FailedMetrics)}");
        }
        return new JobResult($"Extraction completed for {metrics.Count} metric(s)");
    }

    private async Task<JobResult> VectorizeAsync(JobRequest request, IProgress<JobProgressUpdate> progress, CancellationToken cancellationToken)
    {
        var vectorizer = new Vectorizer(_catalog, _seed, _factory, _vectorStore, _embedder, forceReembed: request.Reembed, _logger, _gold);
        var adapter = new Progress<VectorizeProgress>(p =>
        {
            progress.Report(new JobProgressUpdate(
                "vectorize",
                p.Kind.ToString(),
                p.CurrentBatch,
                p.TotalBatches));
        });
        await vectorizer.VectorizeAllAsync(5, adapter, cancellationToken).ConfigureAwait(false);
        return new JobResult("Vectorization completed");
    }

    private async Task<JobResult> RunAllAsync(JobRequest request, IProgress<JobProgressUpdate> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var init = await InitAsync(progress, cancellationToken).ConfigureAwait(false);
        if (!init.Success) return init;
        cancellationToken.ThrowIfCancellationRequested();
        var extractRequest = request with { Kind = JobKind.Extract, Metrics = null, LoadToDb = true };
        var extract = await ExtractAsyncWithAdapter(extractRequest, progress, cancellationToken).ConfigureAwait(false);
        if (!extract.Success) return extract;
        cancellationToken.ThrowIfCancellationRequested();
        var vectorize = await VectorizeAsync(request, progress, cancellationToken).ConfigureAwait(false);
        if (!vectorize.Success) return vectorize;
        return new JobResult("Run all completed");
    }

    private async Task<JobResult> RebuildAsync(IProgress<JobProgressUpdate> progress, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgressUpdate("rebuild", "Rebuilding gold from silver", 0, 1));
        if (_lake is null)
        {
            progress.Report(new JobProgressUpdate("rebuild", "Lake not configured", 1, 1));
            return new JobResult("Lake not configured", Success: false);
        }

        var silver = new SilverTier(_lake, _logger);
        if (silver.Partitions().Count == 0)
        {
            progress.Report(new JobProgressUpdate("rebuild", "No silver partitions to rebuild", 1, 1));
            return new JobResult("No silver partitions to rebuild", Success: false);
        }

        var schemaPath = _goldSchemaPath ?? DuckDbSchemaPath(_schemaPath);
        var rebuilder = new GoldRebuilder(_lake, schemaPath, _logger);
        try
        {
            var result = await rebuilder.RebuildAsync(_seed, _catalog, silver, cancellationToken).ConfigureAwait(false);
            progress.Report(new JobProgressUpdate("rebuild", "Gold rebuilt and swapped", 1, 1));
            return new JobResult($"Gold rebuilt from {result.Partitions} partitions");
        }
        catch (GoldRebuildException ex)
        {
            progress.Report(new JobProgressUpdate("rebuild", "Rebuild validation failed; not swapped", 1, 1));
            return new JobResult(ex.Message, Success: false);
        }
        catch (InvalidOperationException ex)
        {
            progress.Report(new JobProgressUpdate("rebuild", ex.Message, 1, 1));
            return new JobResult(ex.Message, Success: false);
        }
    }

    private static string DuckDbSchemaPath(string sqliteSchemaPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(sqliteSchemaPath)) ?? "sql";
        var root = string.Equals(Path.GetFileName(dir), "sqlite", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(dir) ?? dir
            : dir;
        return Path.Combine(root, "duckdb", "schema.sql");
    }
}
