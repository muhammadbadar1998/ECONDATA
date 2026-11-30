using EconData.Core.Configuration;
using EconData.Core.Logging;
using NLog;
using NLog.Config;
using NLog.Targets;
using NLog.Targets.Wrappers;

namespace EconData.Tests;

public class LoggingSetupTests
{
    [Fact]
    public void WritesRecordsToDatedAndLatestFiles()
    {
        var outputDir = Path.Combine(Path.GetTempPath(), "econdata-logtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDir);
        try
        {
            var solution = Path.Combine(outputDir, "econdata.txt");
            using var logging = LoggingSetup.Build(
                outputDir,
                LogLevel.Info,
                "pipeline",
                console: false,
                solutionLogPath: solution);
            logging.Logger.Info("PROBE-log-12345");
            logging.Factory.Flush();

            var dated = Path.Combine(outputDir, "logs", $"pipeline_{DateTime.UtcNow:yyyy-MM-dd}.log");
            var latest = Path.Combine(outputDir, "pipeline.log");

            Assert.True(File.Exists(dated), $"missing dated log: {dated}");
            Assert.True(File.Exists(latest), $"missing latest log: {latest}");
            Assert.Contains("PROBE-log-12345", File.ReadAllText(dated));
            Assert.Contains("PROBE-log-12345", File.ReadAllText(latest));
            Assert.True(File.Exists(solution), $"missing solution log: {solution}");
            Assert.Contains("PROBE-log-12345", File.ReadAllText(solution));
        }
        finally
        {
            Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public void ConsoleErrorsRouteToStderrAndInfoToStdout()
    {
        var outputDir = Path.Combine(Path.GetTempPath(), "econdata-logstream-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDir);
        try
        {
            using var host = LoggingSetup.Build(outputDir, LogLevel.Info, "pipeline", console: true);
            var configuration = Assert.IsType<LoggingConfiguration>(host.Factory.Configuration);
            var output = Assert.IsType<ConsoleTarget>(configuration.FindTargetByName("console-out"));
            var error = Assert.IsType<ConsoleTarget>(configuration.FindTargetByName("console-err"));
            Assert.Equal("False", output.StdErr?.ToString(), ignoreCase: true);
            Assert.Equal("True", error.StdErr?.ToString(), ignoreCase: true);

            using var chat = LoggingSetup.Build(outputDir, LogLevel.Info, "chat", console: true, consoleToStderr: true);
            var chatConfig = Assert.IsType<LoggingConfiguration>(chat.Factory.Configuration);
            Assert.Equal("True", Assert.IsType<ConsoleTarget>(chatConfig.FindTargetByName("console")).StdErr?.ToString(), ignoreCase: true);
        }
        finally
        {
            Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public void DatedLogAndAsyncQueue_AreBounded()
    {
        var outputDir = Path.Combine(Path.GetTempPath(), "econdata-logbounds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDir);
        try
        {
            using var logging = LoggingSetup.Build(outputDir, LogLevel.Info, "pipeline", console: false);
            var configuration = Assert.IsType<LoggingConfiguration>(logging.Factory.Configuration);
            var wrapper = Assert.IsType<AsyncTargetWrapper>(configuration.FindTargetByName("dated_async"));
            var file = Assert.IsType<FileTarget>(wrapper.WrappedTarget);
            Assert.Equal(LoggingSetup.MaxDatedBytes, file.ArchiveAboveSize);
            Assert.Equal(LoggingSetup.DatedBackupCount, file.MaxArchiveFiles);
            Assert.Equal(AsyncTargetWrapperOverflowAction.Discard, wrapper.OverflowAction);
            Assert.Equal(LoggingSetup.AsyncQueueLimit, wrapper.QueueLimit);
        }
        finally
        {
            Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public void UnknownLogLevel_WarnsAndDefaultsToInfo()
    {
        var outputDir = Path.Combine(Path.GetTempPath(), "econdata-logtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDir);
        try
        {
            var target = new MemoryTarget("memory");
            var config = new AppConfig { OutputDir = outputDir, LogLevel = "INOF" };
            using var logging = LoggingSetup.Build(config, "pipeline", console: false, extraTarget: target);
            logging.Factory.Flush();

            Assert.Equal(LogLevel.Info, LoggingSetup.ParseLevel("INOF"));
            Assert.Contains(target.Logs, line => line.Contains("Unknown LOG_LEVEL", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(outputDir, recursive: true);
        }
    }

    [Fact]
    public void SolutionLogPathUsesOverrideDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "econdata-log-override-" + Guid.NewGuid().ToString("N"));

        var path = LoggingSetup.SolutionLogPath(directory, "/ignored-root");

        Assert.Equal(Path.GetFullPath(Path.Combine(directory, "econdata.txt")), path);
    }

    [Fact]
    public void SolutionLogPathFallsBackToSolutionRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "econdata-log-root");

        Assert.Equal(Path.Combine(root, "logs", "econdata.txt"), LoggingSetup.SolutionLogPath(null, root));
        Assert.Equal(Path.Combine(root, "logs", "econdata.txt"), LoggingSetup.SolutionLogPath("  ", root));
    }

    [Fact]
    public void ParseLevelMapsPythonStyleNames()
    {
        Assert.Equal(LogLevel.Debug, LoggingSetup.ParseLevel("DEBUG"));
        Assert.Equal(LogLevel.Warn, LoggingSetup.ParseLevel("WARN"));
        Assert.Equal(LogLevel.Warn, LoggingSetup.ParseLevel("warning"));
        Assert.Equal(LogLevel.Info, LoggingSetup.ParseLevel("nonsense"));
        Assert.Equal(LogLevel.Trace, LoggingSetup.ParseLevel("TRACE"));
        Assert.Equal(LogLevel.Error, LoggingSetup.ParseLevel("ERROR"));
        Assert.Equal(LogLevel.Fatal, LoggingSetup.ParseLevel("CRITICAL"));
    }
}
