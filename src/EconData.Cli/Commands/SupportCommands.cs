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
    private static AppConfig BuildConfig(string root, Arguments options)
    {
        var overrides = new Dictionary<string, string?>();
        SetOverride(overrides, "CONFIG_PATH", root, options.Value("config"));
        SetOverride(overrides, "OUTPUT_DIR", root, options.Value("output-dir"));
        SetOverride(overrides, "ECONDATA_SQLITE_PATH", root, options.Value("db-path"));
        SetOverride(overrides, "ECONDATA_ENTITIES_PATH", root, options.Value("entities"));
        SetOverride(overrides, "ECONDATA_SQLITE_VEC_PATH", root, options.Value("vec"));
        SetOverride(overrides, "ECONDATA_LAKE_DIR", root, options.Value("lake-dir"));

        var configuration = new ConfigurationBuilder()
            .SetBasePath(root)
            .AddJsonFile(Path.Combine("config", "appsettings.json"), optional: true, reloadOnChange: false)
            .AddEnvironmentVariables()
            .AddInMemoryCollection(overrides)
            .Build();
        return AppConfig.FromConfiguration(configuration);
    }

    private static void SetOverride(IDictionary<string, string?> overrides, string key, string root, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            overrides[key] = CliPaths.Resolve(root, value);
        }
    }

    private static int UnknownCommand(string command, TextWriter output, TextWriter error)
    {
        error.WriteLine($"Unknown command: {command}");
        PrintUsage(output);
        return 1;
    }

    private static void PrintUsage(TextWriter output)
    {
        output.WriteLine("econdata <command> [options]");
        output.WriteLine();
        foreach (var command in CliCommands.All)
        {
            var usage = command == CliCommands.Lake ? $"lake [{LakeCommands.Usage}]" : command;
            var description = command switch
            {
                CliCommands.InitDb => "Create the SQLite dbe_* schema and exit",
                CliCommands.CheckDb => "Verify the SQLite schema integrity and exit",
                CliCommands.Backup => "Copy the SQLite database to --to PATH",
                CliCommands.Doctor => "Readiness check (SDK, DB, schema, sqlite-vec, Ollama, LLM)",
                CliCommands.Extract => "Run the extract/transform/load pipeline",
                CliCommands.Lake => "Initialize/status/build/rebuild/import lake tiers",
                CliCommands.Vectorize => "Build/refresh the semantic catalog",
                CliCommands.Chat => "Ask the catalog",
                _ => string.Empty,
            };
            output.WriteLine($"  {usage,-36} {description}");
        }

        output.WriteLine();
        output.WriteLine("Common options: --config PATH --db-path PATH --entities PATH --vec PATH --output-dir DIR --lake-dir DIR --schema PATH");
        output.WriteLine($"Defaults: config={AppConfig.DefaultMetricsConfigPath}, db={AppConfig.DefaultSqlitePath}, output={AppConfig.DefaultOutputDir}");
    }
}
