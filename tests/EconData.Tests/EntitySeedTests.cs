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
        Assert.Equal(95, seed.MembershipCount);
    }

    [Fact]
    public void EveryMembershipReferenceResolvesAndCPTPPContainsChile()
    {
        var seed = Load();
        var codes = seed.Entities.Select(entity => entity.EntityCode).ToHashSet(StringComparer.Ordinal);

        Assert.All(seed.Memberships, pair =>
        {
            Assert.Contains(pair.Key, codes);
            Assert.All(pair.Value, member => Assert.Contains(member, codes));
        });
        Assert.Contains("CHL", seed.Memberships["CPTPP"]);
        Assert.DoesNotContain("CL", seed.Memberships["CPTPP"]);
    }

    [Fact]
    public void RejectsUnknownMembershipMember()
    {
        var path = WriteSeed("""
            {
              "entities": [
                { "entity_code": "AGG", "entity_name": "Agg", "entity_type": "aggregate", "is_aggregate": true }
              ],
              "memberships": { "AGG": [ "MISSING" ] }
            }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("membership references unknown entity 'MISSING'", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsUnknownAggregateInMemberships()
    {
        var path = WriteSeed("""
            {
              "entities": [
                { "entity_code": "USA", "entity_name": "United States", "entity_type": "country", "is_aggregate": false }
              ],
              "memberships": { "MISSING": [ "USA" ] }
            }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("unknown entity 'MISSING'", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsEmptyEntityCode()
    {
        var path = WriteSeed("""
            { "entities": [ { "entity_code": "", "entity_name": "Empty", "entity_type": "country" } ] }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("empty entity_code", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsDuplicateEntityCodes()
    {
        var path = WriteSeed("""
            {
              "entities": [
                { "entity_code": "USA", "entity_name": "United States", "entity_type": "country" },
                { "entity_code": "USA", "entity_name": "United States again", "entity_type": "country" }
              ]
            }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("Duplicate entity_code 'USA'", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsAliasToUnknownEntity()
    {
        var path = WriteSeed("""
            {
              "entities": [ { "entity_code": "USA", "entity_name": "United States", "entity_type": "country" } ],
              "aliases": [ { "provider": "WB", "provider_code": "US", "entity_code": "MISSING" } ]
            }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("references unknown entity 'MISSING'", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsDuplicateAliases()
    {
        var path = WriteSeed("""
            {
              "entities": [ { "entity_code": "USA", "entity_name": "United States", "entity_type": "country" } ],
              "aliases": [
                { "provider": "WB", "provider_code": "US", "entity_code": "USA" },
                { "provider": "WB", "provider_code": "US", "entity_code": "USA" }
              ]
            }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("Duplicate alias 'WB:US'", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsAliasWithEmptyProvider()
    {
        var path = WriteSeed("""
            {
              "entities": [ { "entity_code": "USA", "entity_name": "United States", "entity_type": "country" } ],
              "aliases": [ { "provider": "", "provider_code": "US", "entity_code": "USA" } ]
            }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("empty provider or provider_code", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsAliasWithEmptyProviderCode()
    {
        var path = WriteSeed("""
            {
              "entities": [ { "entity_code": "USA", "entity_name": "United States", "entity_type": "country" } ],
              "aliases": [ { "provider": "WB", "provider_code": "", "entity_code": "USA" } ]
            }
            """);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => EntitySeed.Load(path));
            Assert.Contains("empty provider or provider_code", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteSeed(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-entities-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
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
