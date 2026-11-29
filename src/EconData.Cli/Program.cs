using System.Globalization;
using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Calendar;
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

internal static class Program
{
    private const string DefaultSchemaPath = "sql/sqlite/schema.sql";

    internal static Task<int> Main(string[] args) => RunAsync(args);

    internal static async Task<int> RunAsync(
        string[] args,
        string? rootDir = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        TextReader? stdin = null,
        CliOverrides? overrides = null)
    {
        var output = stdout ?? Console.Out;
        var error = stderr ?? Console.Error;
        var input = stdin ?? Console.In;

        if (args.Length == 0)
        {
            PrintUsage(output);
            return 1;
        }

        var command = args[0].ToLowerInvariant();
        var options = Arguments.Parse(args, 1);
        var root = rootDir ?? CliPaths.Root();
        var config = BuildConfig(root, options);
        var basename = command == "chat" ? "chat" : "pipeline";
        using var logging = LoggingSetup.Build(config, basename: basename, console: true, consoleToStderr: command == "chat");
        var logger = logging.Logger;

        try
        {
            var exitCode = command switch
            {
                CliCommands.InitDb => InitDb(config, root, options, logger, output),
                CliCommands.CheckDb => CheckDb(config, root, logger, output),
                CliCommands.Backup => BackupDb(config, root, options, logger, output, error),
                CliCommands.Doctor => await DoctorAsync(config, root, logger, output, overrides).ConfigureAwait(false),
                CliCommands.Extract => await ExtractAsync(config, root, options, logger, output, error, overrides).ConfigureAwait(false),
                CliCommands.Lake => await LakeAsync(config, root, options, logger, output, error).ConfigureAwait(false),
                CliCommands.Calendar => await CalendarAsync(config, root, options, logger, output, error, overrides).ConfigureAwait(false),
                CliCommands.Vectorize => await VectorizeAsync(config, root, options, logger, output, overrides).ConfigureAwait(false),
                CliCommands.Chat => await ChatAsync(config, root, options, logger, input, output, error, overrides).ConfigureAwait(false),
                _ => UnknownCommand(command, output, error),
            };

            if (exitCode == 0)
            {
                logger.Info("Command '{Command}' succeeded.", command);
            }
            else
            {
                logger.Warn("Command '{Command}' exited with code {ExitCode}.", command, exitCode);
            }

            return exitCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Error(ex, "Command '{Command}' failed.", command);
            return 1;
        }
    }

    private static int InitDb(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output)
    {
        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));
        var initializer = new SchemaInitializer(factory, logger);
        var ok = initializer.Initialize(CliPaths.Resolve(root, options.Value("schema", DefaultSchemaPath)!));
        if (ok)
        {
            TryCreateVectorTable(factory, config, root, logger);
        }

        output.WriteLine(ok ? "Database schema initialized." : "Database schema initialization failed.");
        return ok ? 0 : 1;
    }

    private static int BackupDb(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output, TextWriter error)
    {
        var sourcePath = CliPaths.Resolve(root, config.SqlitePath);
        if (!File.Exists(sourcePath))
        {
            error.WriteLine($"Database not found: {sourcePath}");
            return 1;
        }

        var to = options.Value("to");
        if (string.IsNullOrWhiteSpace(to))
        {
            error.WriteLine("Usage: backup --to <path>");
            return 1;
        }

        var destination = CliPaths.Resolve(root, to);

        var directory = Path.GetDirectoryName(Path.GetFullPath(destination));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Open the source read-only (no query_only pragma) so VACUUM INTO may write the
        // destination while the live database is never modified.
        var sourceConnection = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
        }.ToString();
        using var connection = new SqliteConnection(sourceConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        // VACUUM INTO produces a compact, consistent snapshot without needing the sqlite3 CLI.
        command.CommandText = "VACUUM INTO @dest;";
        command.Parameters.AddWithValue("@dest", Path.GetFullPath(destination));
        command.ExecuteNonQuery();

        logger.Info("Backup written to {Destination}.", destination);
        output.WriteLine($"Backup written to {destination}.");
        return 0;
    }

    private static int CheckDb(AppConfig config, string root, ILogger logger, TextWriter output)
    {
        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));
        var initializer = new SchemaInitializer(factory, logger);
        var ok = initializer.Verify(out var message);
        output.WriteLine(ok ? $"Database OK ({message})." : $"Database check failed: {message}");
        return ok ? 0 : 1;
    }

    private static async Task<int> DoctorAsync(AppConfig config, string root, ILogger logger, TextWriter output, CliOverrides? overrides)
    {
        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));

        using var http = new HttpClient(overrides?.Handler ?? new HttpClientHandler(), disposeHandler: false);
        var embedder = overrides?.Embedder ?? new OllamaEmbedder(config, http, logger);
        var llm = overrides?.Llm ?? new LLMClient(config, http, logger);

        var service = new DiagnosticsService(
            config,
            factory,
            logger,
            embedder,
            ct => llm.VerifyConnectivityAsync(ct));

        var report = await service.RunAsync(CancellationToken.None).ConfigureAwait(false);

        foreach (var check in report.Checks)
        {
            output.WriteLine($"{check.Diagnosis.ToString().ToUpperInvariant(),-7} {check.Name,-10} {check.Detail}");
        }

        var pass = report.Checks.Count(c => c.Diagnosis == Diagnosis.Pass);
        var warn = report.Checks.Count(c => c.Diagnosis == Diagnosis.Warn);
        var block = report.Checks.Count(c => c.Diagnosis == Diagnosis.Blocker);
        output.WriteLine($"Summary: {pass} pass, {warn} warn, {block} blocker.");

        return report.HasBlockers ? 1 : 0;
    }

    /// <summary>Builds the tier plan from <c>--bronze/--silver/--gold</c>; null keeps legacy behaviour.</summary>
    private static PipelineTiers? ResolveTiers(Arguments options)
    {
        var bronze = options.Has("bronze");
        var silver = options.Has("silver");
        var gold = options.Has("gold");
        return bronze || silver || gold ? new PipelineTiers(bronze, silver, gold) : null;
    }

    private static async Task<int> CalendarAsync(
        AppConfig config,
        string root,
        Arguments options,
        ILogger logger,
        TextWriter output,
        TextWriter error,
        CliOverrides? overrides)
    {
        var action = options.Positional.FirstOrDefault()?.ToLowerInvariant() ?? "sync";
        if (action != "sync")
        {
            error.WriteLine($"Unknown calendar action: {action}");
            return 1;
        }

        var calendarConfig = CalendarConfig.Load(CliPaths.Resolve(root, config.CalendarConfigPath));
        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));
        var loader = new DatabaseLoader(
            factory,
            CliPaths.Resolve(root, options.Value("schema", DefaultSchemaPath)!),
            logger);
        if (!loader.VerifyOrInitSchema())
        {
            error.WriteLine("Failed to initialize the SQLite schema.");
            return 1;
        }

        var seed = EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath));
        loader.SeedEntities(seed.Entities, seed.Aliases);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = options.Value("from") is { } fromText
            ? DateOnly.Parse(fromText, CultureInfo.InvariantCulture)
            : today.AddDays(-calendarConfig.LookbackDays);
        var to = options.Value("to") is { } toText
            ? DateOnly.Parse(toText, CultureInfo.InvariantCulture)
            : today.AddDays(calendarConfig.LookaheadDays);
        if (to < from)
        {
            error.WriteLine("--to must not precede --from.");
            return 1;
        }

        using var http = new HttpClient(overrides?.Handler ?? new HttpClientHandler(), disposeHandler: false);
        var source = overrides?.CalendarSource
            ?? new TradingEconomicsCalendarSource(
                http,
                config.TradingEconomicsApiKey,
                config.TradingEconomicsBaseUrl,
                logger: logger);
        var store = new EconomicEventStore(factory, logger);
        var result = await new CalendarSyncService(source, store, calendarConfig, logger)
            .SyncAsync(from, to)
            .ConfigureAwait(false);
        output.WriteLine(
            $"Calendar sync {from:yyyy-MM-dd}..{to:yyyy-MM-dd}: fetched={result.Fetched} mapped={result.Mapped} stored={result.Stored} skipped={result.Skipped}.");
        return 0;
    }

    private static async Task<int> LakeAsync(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output, TextWriter error)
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
                    var status = await new LakeStatusService(lake, gold, logger).GetAsync().ConfigureAwait(false);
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
                        var result = await rebuilder.RebuildAsync(seed, catalog, silver).ConfigureAwait(false);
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
                        error).ConfigureAwait(false);

                    return exit;
                }

            default:
                output.WriteLine($"Usage: lake [{LakeCommands.Usage}]");
                return 1;
        }
    }

    private static async Task<int> ExtractAsync(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output, TextWriter error, CliOverrides? overrides)
    {
        var catalog = MetricsCatalog.Load(CliPaths.Resolve(root, config.MetricsConfigPath));
        var seed = EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath));

        var metricsOption = options.Value("metrics");
        if (options.Has("metrics") && string.IsNullOrWhiteSpace(metricsOption))
        {
            error.WriteLine("--metrics requires a value (use 'all' or a comma-separated list).");
            return 2;
        }

        var metrics = ResolveMetrics(metricsOption ?? "all", catalog);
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
            ? await runner.RunAsync(metrics, options.Has("db")).ConfigureAwait(false)
            : await runner.RunAsync(metrics, options.Has("db"), tiers).ConfigureAwait(false);
        output.WriteLine(
            $"Extraction complete: {summary.TotalObservations} observations, {summary.ObservationsUpserted} upserted in {summary.ExecutionSeconds:F2}s.");
        if (summary.FailedMetrics.Count > 0)
        {
            error.WriteLine($"Failed metrics: {string.Join(", ", summary.FailedMetrics)}");
            return 1;
        }
        return 0;
    }

    private static async Task<int> VectorizeAsync(AppConfig config, string root, Arguments options, ILogger logger, TextWriter output, CliOverrides? overrides)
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
        var stats = await vectorizer.VectorizeAllAsync(options.IntValue("recent-points", Vectorizer.DefaultRecentPoints)).ConfigureAwait(false);

        output.WriteLine(
            $"Vectorization complete: embedded={stats["embedded"]} updated={stats["updated"]} " +
            $"orphans_removed={stats["orphans_removed"]} errors={stats["errors"]}.");
        return stats["errors"] > 0 ? 1 : 0;
    }

    private static async Task<int> ChatAsync(AppConfig config, string root, Arguments options, ILogger logger, TextReader input, TextWriter output, TextWriter error, CliOverrides? overrides)
    {
        var catalog = MetricsCatalog.Load(CliPaths.Resolve(root, config.MetricsConfigPath));
        var seed = EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath));
        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));
        var store = new VectorStore(factory, CliPaths.Resolve(root, config.SqliteVecExtensionPath), logger);

        var lake = LakePaths.Resolve(root, config.LakeDir);
        lake.EnsureDirectories();
        var gold = new GoldTier(lake.GoldPath, CliPaths.Resolve(root, "sql/duckdb/schema.sql"), logger);

        using var http = new HttpClient(overrides?.Handler ?? new HttpClientHandler(), disposeHandler: false);
        var embedder = overrides?.Embedder ?? new OllamaEmbedder(config, http, logger);
        var llm = overrides?.Llm ?? new LLMClient(config, http, logger);
        var vectorizer = new Vectorizer(catalog, seed, factory, store, embedder, forceReembed: false, logger,
            gold);
        var k = options.IntValue("k", config.RagTopK);

        IRagAnswerer AnswererFactory(string systemPrompt) => new RagAnswerer(vectorizer, llm, k, systemPrompt, logger);

        var chatOptions = new ChatOptions(
            K: k,
            ShowSources: options.Has("show-sources"),
            SystemPromptPath: options.Value("system", string.Empty)!,
            Question: options.Value("question", string.Empty)!);

        return await ChatCommand.RunAsync(
            chatOptions,
            AnswererFactory,
            (_, cancellationToken) => ChatCommand.PreflightAsync(embedder, llm, cancellationToken),
            input,
            output,
            error).ConfigureAwait(false);
    }

    private static void TryCreateVectorTable(SqliteConnectionFactory factory, AppConfig config, string root, ILogger logger)
    {
        try
        {
            new VectorStore(factory, CliPaths.Resolve(root, config.SqliteVecExtensionPath), logger).EnsureVectorTable();
        }
        catch (Exception ex) when (ex is SqliteException or DllNotFoundException or BadImageFormatException)
        {
            logger.Warn("Could not create the sqlite-vec table ({Message}). Run `vectorize` once the extension is available.", ex.Message);
        }
    }

    private static List<string> ResolveMetrics(string metricsOption, MetricsCatalog catalog)
    {
        if (string.Equals(metricsOption, "all", StringComparison.OrdinalIgnoreCase))
        {
            return catalog.Codes.ToList();
        }

        return metricsOption
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(code => catalog.Get(code) is not null)
            .ToList();
    }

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
        output.WriteLine("  init-db                          Create the SQLite dbe_* schema and exit");
        output.WriteLine("  check-db                         Verify the SQLite schema integrity and exit");
        output.WriteLine("  doctor                           Readiness check (SDK, DB, schema, sqlite-vec, Ollama, LLM)");
        output.WriteLine("  lake init                        Idempotently initialize the lake (gold schema + directories)");
        output.WriteLine("  lake status                      Show bronze/silver/gold tier state");
        output.WriteLine("  lake build-gold                  Rebuild gold from silver partitions");
        output.WriteLine("  calendar sync [--from YYYY-MM-DD] [--to YYYY-MM-DD]   Sync the economic calendar (needs TRADING_ECONOMICS_API_KEY)");
        output.WriteLine("  extract [--metrics all|a,b] [--db]   Run the extract/transform/load pipeline");
        output.WriteLine("  vectorize [--reembed] [--recent-points N]   Build/refresh the semantic catalog");
        output.WriteLine("  chat [--question Q] [--k N] [--show-sources] [--system FILE]   Ask the catalog");
        output.WriteLine();
        output.WriteLine("Common options: --config PATH --db-path PATH --entities PATH --vec PATH --output-dir DIR --lake-dir DIR --schema PATH");
        output.WriteLine($"Defaults: config={AppConfig.DefaultMetricsConfigPath}, db={AppConfig.DefaultSqlitePath}, output={AppConfig.DefaultOutputDir}");
    }
}

/// <summary>
/// Test seams for the CLI. Production passes null and uses the real HTTP/Ollama
/// implementations; tests inject fakes and hermetic writers.
/// </summary>
internal sealed record CliOverrides(
    ISeriesSource? Source = null,
    IEmbedder? Embedder = null,
    IChatModel? Llm = null,
    HttpMessageHandler? Handler = null,
    ICalendarEventsSource? CalendarSource = null);
