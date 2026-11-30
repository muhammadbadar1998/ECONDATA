using EconData.Core.Configuration;
using EconData.Core.Entities;

namespace EconData.Tests;

public class MetricsCatalogTests
{
    [Fact]
    public void LoadsAllMetricsFromRepoConfig()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        Assert.Equal(46, catalog.Codes.Count);
        Assert.NotNull(catalog.Get("gdp_usd"));
        Assert.NotNull(catalog.Get("commodity_price_usd"));
        Assert.Equal("commodity", catalog.Get("commodity_price_usd")!.EntityType);
        Assert.Equal("COMMODITY", catalog.Get("commodity_price_usd")!.EntityDimension);
        Assert.Equal("COMM_BRENT", catalog.Get("brent_crude_price_daily")!.FixedEntityCode);
    }

    [Fact]
    public void MetricDetailsAndSynonymsAreLoaded()
    {
        var metric = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")).Get("gdp_usd");

        Assert.NotNull(metric);
        Assert.Equal("NY.GDP.MKTP.CD", metric!.IndicatorCode);
        Assert.Contains("GDP", metric.Synonyms);
        Assert.Equal("Current US$", metric.EffectiveBaseUnit);
    }

    [Fact]
    public void PipelineSettingsAreLoaded()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        Assert.Equal(1960, catalog.Settings.DefaultStartYear);
        Assert.Equal(2060, catalog.Settings.DefaultEndYear);
        Assert.Equal(100, catalog.Settings.DbBatchSize);
    }

    [Fact]
    public void MissingFileThrows()
    {
        var missing = Path.Combine(TestPaths.RepoRoot, "config", "does-not-exist.json");
        Assert.Throws<FileNotFoundException>(() => MetricsCatalog.Load(missing));
    }

    [Fact]
    public void LoadsEntitySelectionAndDimensionFilters()
    {
        var path = WriteConfig("""
            {
              "metrics": [
                {
                  "metric_code": "commodity_price_usd",
                  "metric_name": "Commodity price",
                  "indicator_code": "PALUM",
                  "unit": "USD",
                  "provider": "IMF",
                  "dataset": "PCPS",
                  "entity_type": "commodity",
                  "entity_dimension": "COMMODITY",
                  "dimension_filters": { "UNIT_MEASURE": ["USD"] },
                  "dimension_key": "COMMODITY",
                  "entity_scope": "commodity"
                }
              ]
            }
            """);

        var metric = MetricsCatalog.Load(path).Get("commodity_price_usd");

        Assert.NotNull(metric);
        Assert.Equal("commodity", metric!.EntityType);
        Assert.Equal("COMMODITY", metric.EntityDimension);
        Assert.Equal(string.Empty, metric.FixedEntityCode);
        Assert.Equal(new[] { "USD" }, metric.DimensionFilters["UNIT_MEASURE"]);
    }

    [Theory]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "fixed_entity_code": "USA", "entity_dimension": "geo" }""",
        "fixed_entity_code and entity_dimension")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "entity_type": "planet" }""", "invalid entity_type")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "category": "nonsense" }""", "invalid category")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "frequency": "Hourly" }""", "invalid frequency")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "aggregation": "summ" }""", "invalid aggregation")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "provider": "FRED", "dimension_filters": { "FREQ": ["D"] } }""", "dimension_filters")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "provider": "NOPE" }""", "invalid provider")]
    [InlineData("""{ "metric_code": "", "metric_name": "M", "indicator_code": "I", "unit": "U" }""", "empty metric_code")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "", "unit": "U" }""", "missing required field 'indicator_code'")]
    [InlineData("""{ "metric_code": "m", "metric_name": "", "indicator_code": "I", "unit": "U" }""", "missing required field 'metric_name'")]
    [InlineData("""{ "metric_code": "m", "metric_name": "M", "indicator_code": "I", "unit": "U", "unit_normalization": "x/0" }""", "invalid unit_normalization")]
    public void InvalidCatalogCombinationsAreRejected(string metricJson, string expectedMessage)
    {
        var path = WriteConfig($$"""{ "metrics": [{{metricJson}}] }""");

        var exception = Assert.Throws<InvalidDataException>(() => MetricsCatalog.Load(path));
        Assert.Contains(expectedMessage, exception.Message);
    }

    [Fact]
    public void DuplicateMetricCodesAreRejected()
    {
        var path = WriteConfig("""
            {
              "metrics": [
                { "metric_code": "dup", "metric_name": "A", "indicator_code": "I1", "unit": "U" },
                { "metric_code": "dup", "metric_name": "B", "indicator_code": "I2", "unit": "U" }
              ]
            }
            """);

        var exception = Assert.Throws<InvalidDataException>(() => MetricsCatalog.Load(path));
        Assert.Contains("Duplicate metric_code 'dup'", exception.Message);
    }

    [Fact]
    public void SourceNaturalKeysAreUnique()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));

        var keys = catalog.ByCode.Values
            .Select(metric => (metric.Provider, metric.Dataset, metric.IndicatorCode))
            .ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void FixedEntitiesAndCommodityDimensionsResolveToSeed()
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var codes = seed.Entities.Select(entity => entity.EntityCode).ToHashSet(StringComparer.Ordinal);

        Assert.All(
            catalog.ByCode.Values.Where(metric => !string.IsNullOrEmpty(metric.FixedEntityCode)),
            metric => Assert.Contains(metric.FixedEntityCode, codes));

        Assert.Contains(
            catalog.ByCode.Values,
            metric => metric.EntityType == "commodity"
                && metric.EntityDimension == "COMMODITY"
                && metric.DimensionFilters.ContainsKey("UNIT_MEASURE"));
    }

    private static string WriteConfig(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-metrics-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }
}
