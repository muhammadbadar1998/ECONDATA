using EconData.Core.Entities;

namespace EconData.Tests;

public class EntitySeedTests
{
    private static EntitySeed Load() => EntitySeed.Load(TestPaths.ConfigFile("entities.json"));

    [Fact]
    public void MissingFileThrowsAndBlankPathRejected()
    {
        Assert.Throws<ArgumentException>(() => EntitySeed.Load(" "));
        Assert.Throws<FileNotFoundException>(() => EntitySeed.Load(Path.Combine(Path.GetTempPath(), "missing-entities.json")));
    }

    [Fact]
    public void LoadsExpectedCounts()
    {
        var seed = Load();

        Assert.Equal(218, seed.Entities.Count);
        Assert.Equal(261, seed.Aliases.Count);
        Assert.Equal(96, seed.MembershipCount);
    }

    [Fact]
    public void EveryAliasResolvesToASeededEntity()
    {
        var seed = Load();
        var codes = seed.Entities.Select(entity => entity.EntityCode).ToHashSet(StringComparer.Ordinal);

        Assert.All(seed.Aliases, alias => Assert.Contains(alias.EntityCode, codes));
    }

    [Fact]
    public void SeedsCommodityEntitiesAndProviderAliases()
    {
        var seed = Load();

        Assert.Contains(seed.Entities, entity => entity.EntityCode == "COMM_PALUM" && entity.EntityType == "commodity");
        Assert.Contains(seed.Entities, entity => entity.EntityCode == "COMM_BRENT" && entity.EntityType == "commodity");
        Assert.Contains(seed.Aliases, alias => alias is { Provider: "IMF", ProviderCode: "PALUM", EntityCode: "COMM_PALUM" });
        Assert.Contains(seed.Aliases, alias => alias is { Provider: "Eurostat", ProviderCode: "DE", EntityCode: "DEU" });
    }

    [Fact]
    public void RejectsUnknownEntityType()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-entities-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """
            { "entities": [ { "entity_code": "X", "entity_name": "X", "entity_type": "planet" } ] }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("invalid entity_type", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ContainsWorldAggregateAndItsAlias()
    {
        var seed = Load();

        Assert.Contains(seed.Entities, entity => entity.EntityCode == "WLD" && entity.IsAggregate);
        Assert.Contains(seed.Aliases, alias => alias.Provider == "WB" && alias.ProviderCode == "WLD" && alias.EntityCode == "WLD");
        Assert.True(seed.Memberships.ContainsKey("OECD"));
    }
}
