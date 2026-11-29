using EconData.Core.Cli;

namespace EconData.Tests;

public class CliPathsTests
{
    [Fact]
    public void RootWalksUpToSolutionMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), "econdata-root-" + Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(root, "a", "b");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(root, "EconData.slnx"), string.Empty);
        try
        {
            Assert.Equal(root, CliPaths.Root(nested));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RootFallsBackToStartDirectoryWithoutMarker()
    {
        var dir = Path.Combine(Path.GetTempPath(), "econdata-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Equal(dir, CliPaths.Root(dir));
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    [Fact]
    public void ResolveKeepsAbsolutePathsAndCombinesRelative()
    {
        var root = Path.Combine(Path.GetTempPath(), "root");
        var absolute = Path.Combine(Path.GetTempPath(), "absolute.db");
        Assert.Equal(absolute, CliPaths.Resolve(root, absolute));
        Assert.Equal(Path.Combine(root, "file.db"), CliPaths.Resolve(root, "file.db"));
    }

    [Fact]
    public void MetricOutcomeExposesFields()
    {
        var outcome = new MetricOutcome("gdp_usd", PipelineOutcome.Failed, 2, "why");

        Assert.Equal("gdp_usd", outcome.MetricCode);
        Assert.Equal(PipelineOutcome.Failed, outcome.Outcome);
        Assert.Equal(2, outcome.Observations);
        Assert.Equal("why", outcome.Message);
    }
}
