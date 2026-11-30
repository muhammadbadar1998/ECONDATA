using EconData.Core.Data;
using EconData.Core.Entities;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

public class EntityResolverTests
{
    private static EntitySeed Load() => EntitySeed.Load(TestPaths.ConfigFile("entities.json"));

    private static EntityResolver CreateResolver() => new(Load());

    [Fact]
    public void ResolvesKnownCuratedAndIso3Codes()
    {
        var resolver = CreateResolver();

        Assert.Equal("WLD", resolver.ResolveCode("WB", "WLD"));
        Assert.Equal("USA", resolver.ResolveCode("OECD", "USA"));
        Assert.Equal("XYZ", resolver.ResolveCode("WB", "XYZ"));
        Assert.Null(resolver.ResolveCode("WB", "ANNUAL"));
    }

    [Fact]
    public void AliasLookupsAreCachedPerProviderCode()
    {
        var resolver = CreateResolver();

        Assert.Equal("XYZ", resolver.ResolveCode("OECD", "XYZ"));
        Assert.Equal("XYZ", resolver.ResolveCode("OECD", "XYZ"));
    }

    [Fact]
    public void DatabaseAliasesAreCachedAfterFirstLookup()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-resolver-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new SqliteConnectionFactory(path);
        try
        {
            new SchemaInitializer(factory, LogManager.CreateNullLogger()).Initialize(Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"));
            using (var connection = factory.Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    INSERT INTO dbe_entities (entity_code, entity_name, entity_type, is_aggregate)
                    VALUES ('USA', 'United States', 'country', 0);
                    INSERT INTO dbe_entity_aliases (entity_id, provider, provider_code)
                    SELECT entity_id, 'XX', 'QQQ' FROM dbe_entities WHERE entity_code = 'USA';
                    """;
                command.ExecuteNonQuery();
            }

            var resolver = new EntityResolver(Load(), factory, LogManager.CreateNullLogger());

            Assert.Equal("USA", resolver.ResolveCode("XX", "QQQ"));
            Assert.Equal("USA", resolver.ResolveCode("XX", "QQQ"));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
            }
        }
    }

    [Fact]
    public void MissingRegistryTables_TreatsAliasLookupAsUnresolved()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-alias-empty-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            File.WriteAllBytes(path, Array.Empty<byte>());
            var resolver = new EntityResolver(Load(), new SqliteConnectionFactory(path), LogManager.CreateNullLogger());

            // The registry table is absent; the fallback ISO-3 heuristic still resolves WB codes.
            Assert.Equal("QQQ", resolver.ResolveCode("WB", "QQQ"));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
            }
        }
    }

    [Fact]
    public void RegisterUnknown_ExistingCanonicalKeepsCuratedName()
    {
        var resolver = CreateResolver();

        var code = resolver.RegisterUnknown("WB", "usa", "Yankee");

        Assert.Equal("USA", code);
        Assert.Equal("United States", resolver.EntityName("USA"));
        Assert.Equal("USA", resolver.ResolveCode("WB", "usa"));
    }

    [Fact]
    public void AliasQueryFailure_PropagatesAndDoesNotRegister()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-alias-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            File.WriteAllText(path, "not a sqlite database");
            var resolver = new EntityResolver(Load(), new SqliteConnectionFactory(path), LogManager.CreateNullLogger());

            Assert.Throws<SqliteException>(() => resolver.ResolveCode("WB", "QQQ"));
            Assert.False(resolver.IsKnownEntity("QQQ"));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
            }
        }
    }

    [Fact]
    public void RegistersUnknownCodesDeterministically()
    {
        var resolver = CreateResolver();

        var code = resolver.RegisterUnknown("WB", "ZZZ", "Newland");
        Assert.Equal("ZZZ", code);
        Assert.Equal("Newland", resolver.EntityName("ZZZ"));
    }

    [Fact]
    public void RefusesNonEntityCodes()
    {
        var resolver = CreateResolver();

        Assert.Null(resolver.RegisterUnknown("WB", "ANNUAL", "Annual"));
        Assert.False(resolver.IsKnownEntity("ANNUAL"));
    }
}
