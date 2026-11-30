using EconData.Core.Data;
using EconData.Core.Entities;

namespace EconData.Tests;

public class RegistryRowsTests
{
    private static MetricRecord Metric(string code, params string[] synonyms)
        => new(code, code, "category", "Annual", "U", "none", "d", true, "sum", synonyms,
            "WB", "WDI", "I", "country", "country");

    [Fact]
    public void EntitiesAndMetricsProjectTheSameColumnsAsBothStores()
    {
        var entities = RegistryRows.Entities(new[]
        {
            new EntitySeedRow("WLD", "World", "aggregate", true, null),
            new EntitySeedRow("USA", "United States", "country", false, "WLD"),
        });

        Assert.Equal(new object?[] { "WLD", "World", "aggregate", 1 }, entities[0]);
        Assert.Equal(new object?[] { "USA", "United States", "country", 0 }, entities[1]);

        var metrics = RegistryRows.Metrics(new[] { Metric("gdp_usd", "gdp") });
        Assert.Equal("gdp_usd", metrics[0][0]);
        Assert.Equal(1, metrics[0][7]);
    }

    [Fact]
    public void AliasesMembershipsSynonymsAndSourcesSkipUnknownCodes()
    {
        var ids = new Dictionary<string, int> { ["USA"] = 1, ["WLD"] = 2 };

        var aliases = RegistryRows.Aliases(new[]
        {
            new EntitySeedAlias("WB", "USA", "USA"),
            new EntitySeedAlias("WB", "ZZZ", "ZZZ"),
        }, ids);
        Assert.Single(aliases);
        Assert.Equal(new object?[] { 1, "WB", "USA" }, aliases[0]);

        var memberships = RegistryRows.Memberships(
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["WLD"] = new[] { "USA", "ZZZ" },
                ["ZZZ"] = new[] { "USA" },
            },
            ids);
        Assert.Single(memberships);
        Assert.Equal(new object?[] { 2, 1, "1900-01-01" }, memberships[0]);

        var records = new[] { Metric("gdp_usd", "gdp"), Metric("unknown") };
        var metricIds = new Dictionary<string, int> { ["gdp_usd"] = 5 };

        var synonyms = RegistryRows.MetricSynonyms(records, metricIds);
        Assert.Single(synonyms);
        Assert.Equal(new object?[] { 5, "gdp" }, synonyms[0]);

        var sources = RegistryRows.Sources(records, metricIds);
        Assert.Single(sources);
        Assert.Equal(5, sources[0][3]);
    }
}
