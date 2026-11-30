using EconData.Core.Cli;
using EconData.Core.Configuration;
using NLog;
using NLog.Config;
using NLog.Targets;
using NLog.Targets.Wrappers;

namespace EconData.Core.Logging;

/// <summary>Owns the NLog factory so hosts can also route ASP.NET Core logs through it.</summary>
public sealed record LoggingHost(LogFactory Factory, ILogger Logger) : IDisposable
{
    public void Dispose() => Factory.Shutdown();
}

public static class LoggingSetup
{
    public const string LogTemplate =
        "${longdate} [${level:uppercase=true:padding=-3}] ${logger}: ${message}${onexception:inner=${newline}${exception:format=tostring}}";

    /// <summary>Every component also appends to this single file in the solution root.</summary>
    public const string SolutionLogRelativePath = "logs/econdata.txt";

    internal const long MaxDatedBytes = 50 * 1024 * 1024;
    internal const int DatedBackupCount = 5;
    internal const int AsyncQueueLimit = 10_000;
    private const long MaxLatestBytes = 5 * 1024 * 1024;
    private const int LatestBackupCount = 5;
    private const long MaxSolutionBytes = 20 * 1024 * 1024;
    private const int SolutionBackupCount = 14;

    public static LoggingHost Build(
        AppConfig config,
        string basename = "pipeline",
        bool console = true,
        bool consoleToStderr = false,
        Target? extraTarget = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var level = ParseLevel(config.LogLevel, out var unknown);
        var host = Build(config.OutputDir, level, basename, console, consoleToStderr, extraTarget);
        if (unknown)
        {
            host.Logger.Warn("Unknown LOG_LEVEL '{Level}'; using INFO.", config.LogLevel);
        }

        return host;
    }

    public static LoggingHost Build(
        string outputDir,
        LogLevel level,
        string basename = "pipeline",
        bool console = true,
        bool consoleToStderr = false,
        Target? extraTarget = null,
        string? solutionLogPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(basename);

        var minimum = level;
        var logsDir = Path.Combine(outputDir, "logs");
        Directory.CreateDirectory(logsDir);
        var date = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var datedPath = Path.Combine(logsDir, $"{basename}_{date}.log");
        var latestPath = Path.Combine(outputDir, $"{basename}.log");
        var solutionPath = solutionLogPath ?? SolutionLogPath();

        var config = new LoggingConfiguration();

        // File writes are the slow, contended sink; queue them so request/circuit threads
        // never block on disk. The in-memory (job log) and console targets stay synchronous.
        var dated = Async(new FileTarget("dated")
        {
            FileName = datedPath,
            Layout = LogTemplate,
            ArchiveAboveSize = MaxDatedBytes,
            MaxArchiveFiles = DatedBackupCount,
            KeepFileOpen = true,
        });
        config.AddRule(minimum, LogLevel.Fatal, dated);

        var latest = Async(new FileTarget("latest")
        {
            FileName = latestPath,
            Layout = LogTemplate,
            ArchiveAboveSize = MaxLatestBytes,
            MaxArchiveFiles = LatestBackupCount,
            KeepFileOpen = true,
        });
        config.AddRule(minimum, LogLevel.Fatal, latest);

        var solution = Async(new FileTarget("solution")
        {
            FileName = solutionPath,
            Layout = LogTemplate,
            ArchiveEvery = FileArchivePeriod.Day,
            ArchiveAboveSize = MaxSolutionBytes,
            MaxArchiveFiles = SolutionBackupCount,
            KeepFileOpen = true,
        });
        config.AddRule(minimum, LogLevel.Fatal, solution);

        if (extraTarget is not null)
        {
            config.AddRule(minimum, LogLevel.Fatal, extraTarget);
        }

        if (console)
        {
            if (consoleToStderr)
            {
                config.AddRule(minimum, LogLevel.Fatal, new ConsoleTarget("console")
                {
                    Layout = LogTemplate,
                    StdErr = true,
                });
            }
            else
            {
                if (minimum.Ordinal <= LogLevel.Warn.Ordinal)
                {
                    config.AddRule(minimum, LogLevel.Warn, new ConsoleTarget("console-out")
                    {
                        Layout = LogTemplate,
                        StdErr = false,
                    });
                }

                config.AddRule(LogLevel.Error, LogLevel.Fatal, new ConsoleTarget("console-err")
                {
                    Layout = LogTemplate,
                    StdErr = true,
                });
            }
        }

        var factory = new LogFactory { Configuration = config };
        return new LoggingHost(factory, factory.GetLogger(basename));
    }

    public static string SolutionLogPath()
        => SolutionLogPath(Environment.GetEnvironmentVariable("ECONDATA_LOG_DIR"), CliPaths.Root());

    public static string SolutionLogPath(string? overrideDirectory, string root)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return Path.GetFullPath(Path.Combine(overrideDirectory, "econdata.txt"));
        }

        return Path.Combine(root, SolutionLogRelativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static Target Async(Target target)
        => new AsyncTargetWrapper($"{target.Name}_async", target)
        {
            OverflowAction = AsyncTargetWrapperOverflowAction.Discard,
            QueueLimit = AsyncQueueLimit,
        };

    public static LogLevel ParseLevel(string name) => ParseLevel(name, out _);

    public static LogLevel ParseLevel(string name, out bool unknown)
    {
        ArgumentNullException.ThrowIfNull(name);
        var normalized = name.ToUpperInvariant();
        unknown = normalized is not ("VERBOSE" or "TRACE" or "DEBUG" or "INFO" or "WARN" or "WARNING" or "ERROR" or "FATAL" or "CRITICAL");
        return normalized switch
        {
            "VERBOSE" or "TRACE" => LogLevel.Trace,
            "DEBUG" => LogLevel.Debug,
            "WARN" or "WARNING" => LogLevel.Warn,
            "ERROR" => LogLevel.Error,
            "FATAL" or "CRITICAL" => LogLevel.Fatal,
            _ => LogLevel.Info,
        };
    }
}
