using EconData.Core.Cli;
using EconData.Core.Configuration;
using NLog;
using NLog.Config;
using NLog.Targets;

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
        return Build(config.OutputDir, ParseLevel(config.LogLevel), basename, console, consoleToStderr, extraTarget);
    }

    public static LoggingHost Build(
        string outputDir,
        LogLevel level,
        string basename = "pipeline",
        bool console = true,
        bool consoleToStderr = false,
        Target? extraTarget = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(basename);

        var minimum = level;
        var logsDir = Path.Combine(outputDir, "logs");
        Directory.CreateDirectory(logsDir);
        var date = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var datedPath = Path.Combine(logsDir, $"{basename}_{date}.log");
        var latestPath = Path.Combine(outputDir, $"{basename}.log");
        var solutionPath = SolutionLogPath();

        var config = new LoggingConfiguration();

        var dated = new FileTarget("dated")
        {
            FileName = datedPath,
            Layout = LogTemplate,
            KeepFileOpen = false,
        };
        config.AddRule(minimum, LogLevel.Fatal, dated);

        var latest = new FileTarget("latest")
        {
            FileName = latestPath,
            Layout = LogTemplate,
            ArchiveAboveSize = MaxLatestBytes,
            MaxArchiveFiles = LatestBackupCount,
            KeepFileOpen = false,
        };
        config.AddRule(minimum, LogLevel.Fatal, latest);

        var solution = new FileTarget("solution")
        {
            FileName = solutionPath,
            Layout = LogTemplate,
            ArchiveEvery = FileArchivePeriod.Day,
            ArchiveAboveSize = MaxSolutionBytes,
            MaxArchiveFiles = SolutionBackupCount,
            KeepFileOpen = false,
        };
        config.AddRule(minimum, LogLevel.Fatal, solution);

        if (extraTarget is not null)
        {
            config.AddRule(minimum, LogLevel.Fatal, extraTarget);
        }

        if (console)
        {
            var consoleTarget = new ConsoleTarget("console")
            {
                Layout = LogTemplate,
                StdErr = consoleToStderr,
            };
            config.AddRule(minimum, LogLevel.Fatal, consoleTarget);
        }

        var factory = new LogFactory { Configuration = config };
        return new LoggingHost(factory, factory.GetLogger(basename));
    }

    public static string SolutionLogPath()
        => Path.Combine(CliPaths.Root(), SolutionLogRelativePath.Replace('/', Path.DirectorySeparatorChar));

    public static LogLevel ParseLevel(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.ToUpperInvariant() switch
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
