using NLog;
using NLog.Config;
using NLog.Targets;

namespace EconData.Web.Tests;

/// <summary>Builds an isolated NLog logger that writes to a test target.</summary>
internal static class TestLog
{
    private static readonly List<LogFactory> Factories = new();

    public static ILogger For(Target target)
    {
        var configuration = new LoggingConfiguration();
        configuration.AddRule(LogLevel.Trace, LogLevel.Fatal, target);
        var factory = new LogFactory { Configuration = configuration };
        lock (Factories)
        {
            Factories.Add(factory);
        }

        return factory.GetLogger("test");
    }
}
