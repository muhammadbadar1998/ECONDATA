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
    private static async Task<int> LakeAsync(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        var action = options.Positional.FirstOrDefault()?.ToLowerInvariant() ?? "status";
        var lake = LakePaths.Resolve(root, config.LakeDir);
        var gold = new GoldTier(lake.GoldPath, CliPaths.Resolve(root, "sql/duckdb/schema.sql"), logger);

        switch (action)
        {
            case "init":
                {
                    var initLake = LakePaths.Resolve(root, config.LakeDir);
                    initLake.EnsureDirectories();
                    var initGold = new GoldTier(initLake.GoldPath, CliPaths.Resolve(root, "sql/duckdb/schema.sql"), logger);
                    initGold.EnsureSchema();
                    output.WriteLine($"Lake initialized at {initLake.LakeDir}.");
                    return 0;
                }

            case "status":
                {
                    var status = await new LakeStatusService(lake, gold, logger).GetAsync(cancellationToken).ConfigureAwait(false);
                    output.WriteLine($"Lake: {status.Directory}");
                    foreach (var tier in new[] { status.Bronze, status.Silver, status.Gold })
                    {
                        output.WriteLine(
                            $"  {tier.Tier,-7} present={tier.Present,-5} rows={tier.Rows,-8} files={tier.Files,-4} bytes={tier.Bytes,-10} newest={tier.Newest ?? "-"} detail={tier.Detail}");
                        foreach (var (name, rows) in tier.Tier == "gold" ? status.Tables : tier.Tier == "silver" ? status.Partitions : new Dictionary<string, long>())
                        {
                            output.WriteLine($"          {name} = {rows}");
                        }
                    }

                    return 0;
                }

            case "build-gold":
            case "rebuild":
                {
                    var catalog = MetricsCatalog.Load(CliPaths.Resolve(root, config.MetricsConfigPath));
                    var seed = EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath));
                    var silver = new SilverTier(lake, logger);
                    var rebuilder = new GoldRebuilder(
                        lake,
                        CliPaths.Resolve(root, "sql/duckdb/schema.sql"),
                        logger);
                    try
                    {
                        var result = await rebuilder.RebuildAsync(seed, catalog, silver, cancellationToken).ConfigureAwait(false);
                        output.WriteLine(
                            $"Gold reconciled from {result.Partitions} silver partitions: {result.Total} observations.");
                        return 0;
                    }
                    catch (GoldRebuildException ex)
                    {
                        error.WriteLine(ex.Message);
                        return 1;
                    }
                    catch (InvalidOperationException ex)
                    {
                        error.WriteLine(ex.Message);
                        return 1;
                    }
                }

            case "import-from-sqlite":
                {
                    var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));
                    var writeSilver = options.Has("write-silver");
                    var silver = writeSilver ? new SilverTier(lake, logger) : null;

                    var (exit, _) = await LakeImportCommand.ExecuteAsync(
                        options.Has("dry-run"),
                        writeSilver,
                        gold,
                        factory,
                        silver,
                        output,
                        error,
                        cancellationToken).ConfigureAwait(false);

                    return exit;
                }

            default:
                output.WriteLine($"Usage: lake [{LakeCommands.Usage}]");
                return 1;
        }
    }
}
