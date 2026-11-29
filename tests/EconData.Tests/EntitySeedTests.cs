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

        Assert.Equal(85, seed.Entities.Count);
        Assert.Equal(113, seed.Aliases.Count);
        Assert.Equal(96, seed.MembershipCount);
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
