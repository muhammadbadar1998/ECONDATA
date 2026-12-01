using System.Diagnostics.CodeAnalysis;
using EconData.Core.Ai;
using EconData.Core.Cli;
using EconData.Core.Extraction;
using EconData.Core.Logging;

namespace EconData.Cli;

internal static partial class Program
{
    private const string DefaultSchemaPath = "sql/sqlite/schema.sql";

    internal static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        var cancel = AttachCancelHandler(cancellation);
        try
        {
            return await RunAsync(args, cancellationToken: cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    // coverage-exclusion: SIGINT cannot be raised from an in-process test; the cancellation
    // path is covered by CliProgramTests.CancelledExtract_Returns130AndLeavesNoSilverPartition.
    [ExcludeFromCodeCoverage]
    private static ConsoleCancelEventHandler AttachCancelHandler(CancellationTokenSource cancellation)
    {
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += cancel;
        return cancel;
    }

    internal static async Task<int> RunAsync(
        string[] args,
        string? rootDir = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        TextReader? stdin = null,
        CliOverrides? overrides = null,
        CancellationToken cancellationToken = default)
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
        if (!ValidateOptions(command, options, error))
        {
            return 2;
        }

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
                CliCommands.Extract => await ExtractAsync(config, root, options, logger, output, error, overrides, cancellationToken).ConfigureAwait(false),
                CliCommands.Lake => await LakeAsync(config, root, options, logger, output, error, cancellationToken).ConfigureAwait(false),
                CliCommands.Vectorize => await VectorizeAsync(config, root, options, logger, output, overrides, cancellationToken).ConfigureAwait(false),
                CliCommands.Chat => await ChatAsync(config, root, options, logger, input, output, error, overrides, cancellationToken).ConfigureAwait(false),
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
        catch (OperationCanceledException)
        {
            error.WriteLine($"Command '{command}' cancelled.");
            logger.Warn("Command '{Command}' cancelled.", command);
            return 130;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Error(ex, "Command '{Command}' failed.", command);
            return 1;
        }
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
    HttpMessageHandler? Handler = null);
