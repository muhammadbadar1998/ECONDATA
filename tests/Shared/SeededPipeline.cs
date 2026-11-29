using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using NLog;

namespace EconData.TestSupport;

/// <summary>Seeds a temporary SQLite database by running the real pipeline for a fixture.</summary>
public static class SeededPipeline
{
    public static async Task<SqliteConnectionFactory> CreateAsync(
        TempStore store,
        string schemaPath,
        string configDirectory,
        IReadOnlyList<string> metrics,
        ILogger logger,
        ISeriesSource? source = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(metrics);

        var catalog = MetricsCatalog.Load(Path.Combine(configDirectory, "metrics.json"));
        var seed = EntitySeed.Load(Path.Combine(configDirectory, "entities.json"));
        var factory = new SqliteConnectionFactory(store.DatabasePath);
        var runner = new PipelineRunner(
            catalog,
            seed,
            factory,
            schemaPath,
            source ?? new FakeSource(),
            logger);

        await runner.RunAsync(metrics, loadToDb: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        return factory;
    }
}
