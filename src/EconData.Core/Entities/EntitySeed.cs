using System.Text.Json;
using System.Text.Json.Serialization;
using EconData.Core.Configuration;
using EconData.Core.Serialization;

namespace EconData.Core.Entities;

/// <summary>A seed entity row (canonical entity plus its aggregate/metadata flags).</summary>
public sealed record EntitySeedRow(
    [property: JsonPropertyName("entity_code")] string EntityCode,
    [property: JsonPropertyName("entity_name")] string EntityName,
    [property: JsonPropertyName("entity_type")] string EntityType,
    [property: JsonPropertyName("is_aggregate")] bool IsAggregate,
    [property: JsonPropertyName("parent_entity_code")] string? ParentEntityCode);

/// <summary>A provider-code to canonical-entity alias.</summary>
public sealed record EntitySeedAlias(
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("provider_code")] string ProviderCode,
    [property: JsonPropertyName("entity_code")] string EntityCode);

/// <summary>
/// Seed entities, aliases, and aggregate memberships loaded from
/// <c>config/entities.json</c> (exported once from the Python <c>src/entities.py</c>).
/// </summary>
public sealed class EntitySeed
{
    public IReadOnlyList<EntitySeedRow> Entities { get; }
    public IReadOnlyList<EntitySeedAlias> Aliases { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Memberships { get; }

    /// <summary>Total number of aggregate membership pairs across all aggregate entities.</summary>
    public int MembershipCount => Memberships.Values.Sum(members => members.Count);

    private EntitySeed(
        IReadOnlyList<EntitySeedRow> entities,
        IReadOnlyList<EntitySeedAlias> aliases,
        IReadOnlyDictionary<string, IReadOnlyList<string>> memberships)
    {
        Entities = entities;
        Aliases = aliases;
        Memberships = memberships;
    }

    public static EntitySeed Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Entity seed file not found: {path}", path);
        }

        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<EntitySeedFile>(stream, JsonDefaults.Options)
                   ?? throw new InvalidDataException($"Entity seed file is empty or invalid: {path}");

        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in file.Entities)
        {
            if (string.IsNullOrWhiteSpace(entity.EntityCode))
            {
                throw new InvalidDataException("Entity entry has an empty entity_code.");
            }

            if (!codes.Add(entity.EntityCode))
            {
                throw new InvalidDataException($"Duplicate entity_code '{entity.EntityCode}'.");
            }

            if (!Vocabulary.EntityTypes.Contains(entity.EntityType))
            {
                throw new InvalidDataException(
                    $"Entity '{entity.EntityCode}' has invalid entity_type '{entity.EntityType}'. " +
                    $"Expected one of: {string.Join(", ", Vocabulary.EntityTypes)}.");
            }
        }

        var aliasKeys = new HashSet<(string Provider, string ProviderCode)>();
        foreach (var alias in file.Aliases)
        {
            if (string.IsNullOrWhiteSpace(alias.Provider) || string.IsNullOrWhiteSpace(alias.ProviderCode))
            {
                throw new InvalidDataException(
                    $"Alias for entity '{alias.EntityCode}' has an empty provider or provider_code.");
            }

            if (!codes.Contains(alias.EntityCode))
            {
                throw new InvalidDataException(
                    $"Alias '{alias.Provider}:{alias.ProviderCode}' references unknown entity '{alias.EntityCode}'.");
            }

            if (!aliasKeys.Add((alias.Provider, alias.ProviderCode)))
            {
                throw new InvalidDataException($"Duplicate alias '{alias.Provider}:{alias.ProviderCode}'.");
            }
        }

        foreach (var (aggregate, members) in file.Memberships)
        {
            if (!codes.Contains(aggregate))
            {
                throw new InvalidDataException(
                    $"Aggregate membership references unknown entity '{aggregate}'.");
            }

            foreach (var member in members)
            {
                if (!codes.Contains(member))
                {
                    throw new InvalidDataException(
                        $"Aggregate '{aggregate}' membership references unknown entity '{member}'.");
                }
            }
        }

        var memberships = file.Memberships.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<string>)entry.Value);
        return new EntitySeed(file.Entities, file.Aliases, memberships);
    }

    private sealed class EntitySeedFile
    {
        [JsonPropertyName("entities")] public List<EntitySeedRow> Entities { get; init; } = new();
        [JsonPropertyName("aliases")] public List<EntitySeedAlias> Aliases { get; init; } = new();
        [JsonPropertyName("memberships")] public Dictionary<string, List<string>> Memberships { get; init; } = new();
    }
}
