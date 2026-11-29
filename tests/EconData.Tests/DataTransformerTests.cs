using EconData.Core.Configuration;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Transform;

namespace EconData.Tests;

public class DataTransformerTests
{
    [Fact]
    public void SkipsBadTokensOutOfWindowPeriodsAndUnknownEntities()
    {
        var catalog = LoadSingleMetric(startYear: 2000, endYear: 2001, normalization: "x");
        var raw = new List<RawSeries>
        {
            new(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "1999", "2000", "2002", "not-a-period" },
                new[] { "1", "2", "3", "4" },
                "United States"),
            new(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2024", "2024" },
                new[] { "NaN", "not-a-number" },
                "United States"),
            new(
                new Dictionary<string, string>(),
                new[] { "2024" },
                new[] { "1" },
                "NOT_AN_ENTITY"),
        };

        var records = DataTransformer.TransformSeriesList("gdp_usd", raw, catalog, CreateResolver());

        var record = Assert.Single(records);
        Assert.Equal(new DateOnly(2000, 1, 1), record.StartDate);
    }

    [Fact]
    public void UnsafeUnitNormalizationSkipsRow()
    {
        var catalog = LoadSingleMetric(startYear: null, endYear: null, normalization: "x/0");
        var raw = new List<RawSeries>
        {
            new(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2024" },
                new[] { "10" },
                "United States"),
        };

        Assert.Empty(DataTransformer.TransformSeriesList("gdp_usd", raw, catalog, CreateResolver()));
    }

    [Fact]
    public void WithoutResolverUsesProviderCodeDirectly()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var raw = new List<RawSeries>
        {
            new(
                new Dictionary<string, string> { ["country"] = "usa" },
                new[] { "2024" },
                new[] { "10" },
                "United States"),
        };

        var record = Assert.Single(DataTransformer.TransformSeriesList("gdp_usd", raw, catalog, entityResolver: null));

        Assert.Equal("USA", record.EntityCode);
        Assert.Equal("USA", record.EntityName);
    }

    private static MetricsCatalog LoadSingleMetric(int? startYear, int? endYear, string normalization)
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-metric-" + Guid.NewGuid().ToString("N") + ".json");
        var start = startYear is null ? "null" : startYear.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var end = endYear is null ? "null" : endYear.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(path, $$"""
            {"pipeline_settings":{},"metrics":[{
              "metric_code":"gdp_usd","metric_name":"GDP","provider":"WB","dataset":"WDI",
              "indicator_code":"NY.GDP.MKTP.CD","unit":"USD","base_unit":"USD",
              "start_year":{{start}},"end_year":{{end}},"unit_normalization":"{{normalization}}"
            }]}
            """);
        try
        {
            return MetricsCatalog.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static EntityResolver CreateResolver()
        => new(EntitySeed.Load(TestPaths.ConfigFile("entities.json")));

    [Fact]
    public void ResolvesEntitiesAndDedupesByEntityAndStartDate()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var raw = new List<RawSeries>
        {
            new(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2023", "2024", "2024" },
                new[] { "21.0", "22.0", "22.0" },
                "United States"),
        };

        var records = DataTransformer.TransformSeriesList("gdp_usd", raw, catalog, CreateResolver());

        Assert.Equal(2, records.Count);
        Assert.All(records, record => Assert.Equal("USA", record.EntityCode));
        Assert.Contains(records, record => record.StartDate == new DateOnly(2024, 1, 1));
    }

    [Fact]
    public void DropsSeriesWhoseProviderCodeIsNotAnEntity()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var resolver = CreateResolver();
        var raw = new List<RawSeries>
        {
            new(
                new Dictionary<string, string> { ["country"] = "ANNUAL" },
                new[] { "2024" },
                new[] { "10.0" },
                "Annual"),
            new(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2024" },
                new[] { "22.0" },
                "United States"),
        };

        var records = DataTransformer.TransformSeriesList("gdp_usd", raw, catalog, resolver);

        var record = Assert.Single(records);
        Assert.Equal("USA", record.EntityCode);
        Assert.False(resolver.IsKnownEntity("ANNUAL"));
    }

    [Fact]
    public void SkipsNonNumericAndUnparseableRows()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var raw = new List<RawSeries>
        {
            new(
                new Dictionary<string, string> { ["country"] = "USA" },
                new[] { "2023", "bad", "2024" },
                new[] { "1.0", "NA", null },
                null),
        };

        var records = DataTransformer.TransformSeriesList("unknown_metric", raw, catalog, CreateResolver());

        Assert.Single(records);
        Assert.Equal("2023", records[0].PeriodStr);
    }
}
