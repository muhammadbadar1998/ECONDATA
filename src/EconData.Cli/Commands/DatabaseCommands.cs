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
            ct => llm.VerifyConnectivityAsync(ct),
            root);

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
}
