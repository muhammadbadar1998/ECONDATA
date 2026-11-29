using EconData.Web.Services;

namespace EconData.Web.Tests;

public class DashboardWidgetFactoryTests
{
    [Fact]
    public void Series_MapsEntityAndMetric()
    {
        var widget = DashboardWidgetFactory.Create(
            new WidgetDraft("series", Entity: "USA", Metric: "gdp_usd"), y: 0, id: "w1");

        Assert.Equal("w1", widget.Id);
        Assert.Equal("series", widget.Type);
        Assert.Equal("USA", widget.Config.Entity);
        Assert.Equal("gdp_usd", widget.Config.Metric);
        Assert.Null(widget.Config.Kind);
        Assert.Null(widget.Config.Period);
        Assert.Null(widget.Config.Direction);
        Assert.Null(widget.Config.MetricA);
        Assert.Null(widget.Config.MetricB);
        Assert.Null(widget.Config.Periods);
    }

    [Fact]
    public void Growth_MapsKindAndPeriods_NotPeriodOrDirection()
    {
        var widget = DashboardWidgetFactory.Create(
            new WidgetDraft("growth", Entity: "USA", Metric: "gdp_usd", Kind: "cagr", Periods: 7),
            y: 1,
            id: "w2");

        Assert.Equal("USA", widget.Config.Entity);
        Assert.Equal("gdp_usd", widget.Config.Metric);
        Assert.Equal("cagr", widget.Config.Kind);
        Assert.Equal(7, widget.Config.Periods);
        Assert.Null(widget.Config.Period);
        Assert.Null(widget.Config.Direction);
        Assert.Contains("cagr", widget.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void Growth_ClampsPeriodsAndDefaultsKind()
    {
        var widget = DashboardWidgetFactory.Create(
            new WidgetDraft("growth", Entity: "USA", Metric: "gdp_usd", Periods: 999),
            y: 0);

        Assert.Equal(50, widget.Config.Periods);
        Assert.Equal("yoy", widget.Config.Kind);
    }

    [Fact]
    public void Ranking_MapsPeriodAndDirection()
    {
        var widget = DashboardWidgetFactory.Create(
            new WidgetDraft("ranking", Metric: "gdp_usd", Period: "2024-01-01", Direction: "asc"),
            y: 0);

        Assert.Null(widget.Config.Entity);
        Assert.Equal("gdp_usd", widget.Config.Metric);
        Assert.Equal("2024-01-01", widget.Config.Period);
        Assert.Equal("asc", widget.Config.Direction);
        Assert.Null(widget.Config.Kind);
    }

    [Fact]
    public void Correlation_MapsMetricAAndBAndPeriod()
    {
        var widget = DashboardWidgetFactory.Create(
            new WidgetDraft("correlation", Period: "2024-01-01", MetricA: "gdp_usd", MetricB: "population"),
            y: 0);

        Assert.Equal("gdp_usd", widget.Config.MetricA);
        Assert.Equal("population", widget.Config.MetricB);
        Assert.Equal("2024-01-01", widget.Config.Period);
        Assert.Null(widget.Config.Metric);
        Assert.Null(widget.Config.Entity);
    }

    [Fact]
    public void GlobalWidgets_HaveNoRequiredConfig()
    {
        foreach (var type in new[] { "coverage", "runs", "freshness" })
        {
            var widget = DashboardWidgetFactory.Create(new WidgetDraft(type), y: 0);
            Assert.Null(widget.Config.Entity);
            Assert.Null(widget.Config.Metric);
            Assert.Null(DashboardLayoutStore.Validate(new DashboardLayout(1, new[] { widget })));
        }
    }

    [Fact]
    public void EveryAllowedType_IsValidAfterCreation()
    {
        var drafts = new[]
        {
            new WidgetDraft("series", Entity: "USA", Metric: "gdp_usd", Period: "2024-01-01"),
            new WidgetDraft("coverage"),
            new WidgetDraft("snapshot", Entity: "USA"),
            new WidgetDraft("runs"),
            new WidgetDraft("growth", Entity: "USA", Metric: "gdp_usd", Period: "2024-01-01"),
            new WidgetDraft("ranking", Metric: "gdp_usd", Period: "2024-01-01"),
            new WidgetDraft("correlation", Period: "2024-01-01", MetricA: "gdp_usd", MetricB: "population"),
            new WidgetDraft("freshness"),
        };

        foreach (var draft in drafts)
        {
            var widget = DashboardWidgetFactory.Create(draft, y: 0);
            var error = DashboardLayoutStore.Validate(new DashboardLayout(1, new[] { widget }));
            Assert.True(error is null, $"{draft.Type}: {error}");
        }
    }

    [Fact]
    public void UnknownType_IsRejected()
        => Assert.Throws<ArgumentException>(() => DashboardWidgetFactory.Create(new WidgetDraft("pie"), y: 0));

    [Fact]
    public void Validate_RejectsMissingAndInvalidTypeConfig()
    {
        var missing = DashboardWidgetFactory.Create(new WidgetDraft("growth", Entity: "USA"), y: 0, id: "w");
        Assert.NotNull(DashboardLayoutStore.Validate(new DashboardLayout(1, new[] { missing })));

        var badKind = missing with { Config = missing.Config with { Kind = "bogus" } };
        Assert.NotNull(DashboardLayoutStore.Validate(new DashboardLayout(1, new[] { badKind })));

        var badDirection = DashboardWidgetFactory.Create(
            new WidgetDraft("ranking", Metric: "gdp_usd", Period: "2024-01-01"), y: 0);
        badDirection = badDirection with { Config = badDirection.Config with { Direction = "sideways" } };
        Assert.NotNull(DashboardLayoutStore.Validate(new DashboardLayout(1, new[] { badDirection })));
    }

    [Fact]
    public void ApplyEdit_GrowthPreservesEntityMetricKindAndPeriods()
    {
        var growth = DashboardWidgetFactory.Create(
            new WidgetDraft("growth", Entity: "USA", Metric: "gdp_usd", Kind: "cagr", Periods: 7),
            y: 0,
            id: "w");

        var edited = DashboardWidgetFactory.ApplyEdit(growth, "New title", "DEU", "cpi");

        Assert.Equal("w", edited.Id);
        Assert.Equal("New title", edited.Title);
        Assert.Equal("USA", edited.Config.Entity);
        Assert.Equal("gdp_usd", edited.Config.Metric);
        Assert.Equal("cagr", edited.Config.Kind);
        Assert.Equal(7, edited.Config.Periods);
    }

    [Fact]
    public void ApplyEdit_SeriesUpdatesEntityMetricAndTrimsTitle()
    {
        var series = DashboardWidgetFactory.Create(
            new WidgetDraft("series", Entity: "USA", Metric: "gdp_usd"),
            y: 0);

        var edited = DashboardWidgetFactory.ApplyEdit(series, "  US GDP  ", "DEU", "cpi");

        Assert.Equal("DEU", edited.Config.Entity);
        Assert.Equal("cpi", edited.Config.Metric);
        Assert.Equal("US GDP", edited.Title);
    }

    [Fact]
    public void ApplyEdit_BlankTitleKeepsThePreviousTitle()
    {
        var series = DashboardWidgetFactory.Create(
            new WidgetDraft("series", Entity: "USA", Metric: "gdp_usd"),
            y: 0,
            id: "w");

        var edited = DashboardWidgetFactory.ApplyEdit(series, "   ", "USA", "gdp_usd");

        Assert.Equal(series.Title, edited.Title);
    }
}
