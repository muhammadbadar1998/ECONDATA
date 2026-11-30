using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Cli;
using EconData.Core.Cli.Chat;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Diagnostics;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using EconData.Core.Logging;
using EconData.Core.Rag;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using NLog;

namespace EconData.Cli;

internal static partial class Program
{
    private static PipelineTiers? ResolveTiers(Arguments options)
    {
        var bronze = options.Has("bronze");
        var silver = options.Has("silver");
        var gold = options.Has("gold");
        return bronze || silver || gold ? new PipelineTiers(bronze, silver, gold) : null;
    }

    private static async Task<int> ExtractAsync(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output, TextWriter error, CliOverrides? overrides, CancellationToken cancellationToken = default)
    {
        if (options.Has("dry-run"))
        {
            error.WriteLine("extract does not implement --dry-run; use 'lake import-from-sqlite --dry-run' for a preview.");
            return 2;
        }

        var catalog = MetricsCatalog.Load(CliPaths.Resolve(root, config.MetricsConfigPath));
        var seed = EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath));

        var metricsOption = options.Value("metrics");
        if (options.Has("metrics") && string.IsNullOrWhiteSpace(metricsOption))
        {
            error.WriteLine("--metrics requires a value (use 'all' or a comma-separated list).");
            return 2;
        }

        var metrics = PipelineSelection.Parse(metricsOption ?? "all", catalog);
        if (metrics.Count == 0)
        {
            output.WriteLine($"No valid metric codes specified. Available: {string.Join(", ", catalog.Codes)}");
            return 1;
        }

        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));
        using var http = new HttpClient(overrides?.Handler ?? new HttpClientHandler(), disposeHandler: false);
        var source = overrides?.Source ?? new CompositeSeriesSource(
            new DBnomicsExtractor(http, config.DbNomicsBaseUrl, logger: logger),
            new FredExtractor(http, config.FredApiKey, logger: logger),
            new EiaExtractor(http, config.EiaApiKey, logger: logger));
        var lake = LakePaths.Resolve(root, config.LakeDir);
        lake.EnsureDirectories();
        var runner = new PipelineRunner(
            catalog,
            seed,
            factory,
            CliPaths.Resolve(root, options.Value("schema", DefaultSchemaPath)!),
            source,
            logger,
            lake: lake);

        var tiers = ResolveTiers(options);
        var summary = tiers is null
            ? await runner.RunAsync(metrics, options.Has("db"), cancellationToken: cancellationToken).ConfigureAwait(false)
            : await runner.RunAsync(metrics, options.Has("db"), tiers, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (PipelineStatus.Evaluate(summary) != PipelineRunStatus.Success)
        {
            if (summary.FailedMetrics.Count > 0)
            {
                error.WriteLine($"Failed metrics: {string.Join(", ", summary.FailedMetrics)}");
            }

            return 1;
        }

        output.WriteLine(
            $"Extraction complete: {summary.TotalObservations} observations, {summary.ObservationsUpserted} upserted in {summary.ExecutionSeconds:F2}s.");
        return 0;
    }

    private static async Task<int> VectorizeAsync(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output, CliOverrides? overrides, CancellationToken cancellationToken = default)
    {
        var catalog = MetricsCatalog.Load(CliPaths.Resolve(root, config.MetricsConfigPath));
        var seed = EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath));
        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));

        new SchemaInitializer(factory, logger).Initialize(CliPaths.Resolve(root, options.Value("schema", DefaultSchemaPath)!));
        var store = new VectorStore(factory, CliPaths.Resolve(root, config.SqliteVecExtensionPath), logger);

        var lake = LakePaths.Resolve(root, config.LakeDir);
        lake.EnsureDirectories();
        var gold = new GoldTier(lake.GoldPath, CliPaths.Resolve(root, "sql/duckdb/schema.sql"), logger);

        using var http = new HttpClient(overrides?.Handler ?? new HttpClientHandler(), disposeHandler: false);
        var embedder = overrides?.Embedder ?? new OllamaEmbedder(config, http, logger);
        var vectorizer = new Vectorizer(catalog, seed, factory, store, embedder, options.Has("reembed"), logger,
            gold);
        var stats = await vectorizer.VectorizeAllAsync(options.IntValue("recent-points", config.RagRecentPoints), cancellationToken: cancellationToken).ConfigureAwait(false);

        output.WriteLine(
            $"Vectorization complete: embedded={stats["embedded"]} updated={stats["updated"]} " +
            $"orphans_removed={stats["orphans_removed"]} errors={stats["errors"]}.");
        return stats["errors"] > 0 ? 1 : 0;
    }

    private static void TryCreateVectorTable(SqliteConnectionFactory factory, AppConfig config, string root, ILogger logger)
    {
        try
        {
            new VectorStore(factory, CliPaths.Resolve(root, config.SqliteVecExtensionPath), logger).EnsureVectorTable();
        }
        catch (Exception ex) when (ex is SqliteException or DllNotFoundException or BadImageFormatException or VectorStoreException)
        {
            logger.Warn("Could not create the sqlite-vec table ({Message}). Run `vectorize` once the extension is available.", ex.Message);
        }
    }
}
