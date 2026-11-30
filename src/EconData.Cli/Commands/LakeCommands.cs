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

        switch (action)
        {
            case "status":
                {
                    var status = await new LakeStatusService(lake, logger).GetAsync(cancellationToken).ConfigureAwait(false);
                    output.WriteLine($"Lake: {status.Directory}");
                    foreach (var tier in new[] { status.Bronze, status.Silver })
                    {
                        output.WriteLine(
                            $"  {tier.Tier,-7} present={tier.Present,-5} rows={tier.Rows,-8} files={tier.Files,-4} bytes={tier.Bytes,-10} newest={tier.Newest ?? "-"} detail={tier.Detail}");
                        if (tier.Tier == "silver")
                        {
                            foreach (var (name, rows) in status.Partitions)
                            {
                                output.WriteLine($"          {name} = {rows}");
                            }
                        }
                    }

                    output.WriteLine("Analytics and chat serve from SQLite (output/econdata.db).");
                    return 0;
                }

            default:
                output.WriteLine($"Usage: lake [{LakeCommands.Usage}]");
                return 1;
        }
    }
}
