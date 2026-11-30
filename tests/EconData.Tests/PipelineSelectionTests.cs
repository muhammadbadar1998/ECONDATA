using EconData.Core.Cli;
using EconData.Core.Configuration;

namespace EconData.Tests;

public class PipelineSelectionTests
{
    private static MetricsCatalog Catalog() => MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

    [Fact]
    public void AllAndEmptyMeanTheWholeCatalog()
    {
        var catalog = Catalog();

        Assert.Equal(catalog.Codes, PipelineSelection.Parse("all", catalog));
        Assert.Equal(catalog.Codes, PipelineSelection.Parse(" ALL ", catalog));
        Assert.Equal(catalog.Codes, PipelineSelection.Parse(null, catalog));
        Assert.Equal(catalog.Codes, PipelineSelection.Resolve(catalog, null));
        Assert.Equal(catalog.Codes, PipelineSelection.Resolve(catalog, Array.Empty<string>()));
    }

    [Fact]
    public void ListsAreFilteredToKnownCodesAndDeduplicated()
    {
        var catalog = Catalog();

        var selected = PipelineSelection.Parse("gdp_usd, not_a_metric, gdp_usd, population ", catalog);

        Assert.Equal(new[] { "gdp_usd", "population" }, selected);
        Assert.Empty(PipelineSelection.Resolve(catalog, new[] { "not_a_metric" }));
    }
}

public class PipelineStatusTests
{
    private static PipelineSummary Summary(params PipelineOutcome[] outcomes)
        => new(
            0,
            0,
            0.1,
            outcomes.Select((outcome, index) => new MetricOutcome($"m{index}", outcome, 0, null)).ToList());

    [Fact]
    public void SuccessPartialFailedAndZeroAreDefinedOnce()
    {
        Assert.Equal(PipelineRunStatus.Success, PipelineStatus.Evaluate(Summary(PipelineOutcome.Succeeded, PipelineOutcome.Skipped)));
        Assert.Equal(PipelineRunStatus.Partial, PipelineStatus.Evaluate(Summary(PipelineOutcome.Succeeded, PipelineOutcome.Failed)));
        Assert.Equal(PipelineRunStatus.Failed, PipelineStatus.Evaluate(Summary(PipelineOutcome.Failed, PipelineOutcome.Failed)));
        Assert.Equal(PipelineRunStatus.Success, PipelineStatus.Evaluate(Summary()));
        Assert.Equal(PipelineRunStatus.Failed, PipelineStatus.Evaluate(Summary(PipelineOutcome.Skipped)));
        Assert.Equal("SUCCESS", PipelineStatus.ToWire(PipelineRunStatus.Success));
        Assert.Equal("PARTIAL", PipelineStatus.ToWire(PipelineRunStatus.Partial));
        Assert.Equal("FAILED", PipelineStatus.ToWire(PipelineRunStatus.Failed));
    }

    [Fact]
    public void SummarySucceededAgreesWithTheSharedStatus()
    {
        var success = Summary(PipelineOutcome.Succeeded);
        var partial = Summary(PipelineOutcome.Succeeded, PipelineOutcome.Failed);

        Assert.True(success.Succeeded);
        Assert.False(partial.Succeeded);
        Assert.True(Summary().Succeeded);
    }
}
