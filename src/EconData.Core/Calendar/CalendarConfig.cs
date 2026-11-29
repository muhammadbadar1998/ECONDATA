using System.Text.Json;
using System.Text.Json.Serialization;
using EconData.Core.Serialization;

namespace EconData.Core.Calendar;

/// <summary>
/// Trading Economics country-name mapping and sync window from
/// <c>config/calendar.json</c>. Unknown or explicitly skipped countries are ignored.
/// </summary>
public sealed class CalendarConfig
{
    private readonly Dictionary<string, string> _countries;

    public int LookbackDays { get; }
    public int LookaheadDays { get; }
    public IReadOnlyDictionary<string, string> Countries => _countries;
    public IReadOnlySet<string> Skip { get; }

    private CalendarConfig(int lookbackDays, int lookaheadDays, Dictionary<string, string> countries, IReadOnlySet<string> skip)
    {
        LookbackDays = lookbackDays;
        LookaheadDays = lookaheadDays;
        _countries = countries;
        Skip = skip;
    }

    public static CalendarConfig Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Calendar config file not found: {path}", path);
        }

        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<CalendarConfigFile>(stream, JsonDefaults.Options)
                   ?? throw new InvalidDataException($"Calendar config is empty or invalid: {path}");

        var countries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, code) in file.Countries)
        {
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(code))
            {
                countries[name.Trim()] = code.Trim();
            }
        }

        var skip = new HashSet<string>(file.Skip, StringComparer.OrdinalIgnoreCase);
        return new CalendarConfig(file.LookbackDays, file.LookaheadDays, countries, skip);
    }

    /// <summary>Maps a provider country name to a canonical entity code, or null to skip it.</summary>
    public string? ResolveCountry(string? countryName)
    {
        if (string.IsNullOrWhiteSpace(countryName))
        {
            return null;
        }

        var name = countryName.Trim();
        if (Skip.Contains(name))
        {
            return null;
        }

        return _countries.TryGetValue(name, out var code) ? code : null;
    }

    private sealed class CalendarConfigFile
    {
        [JsonPropertyName("lookback_days")] public int LookbackDays { get; init; } = 730;
        [JsonPropertyName("lookahead_days")] public int LookaheadDays { get; init; } = 90;
        [JsonPropertyName("countries")] public Dictionary<string, string> Countries { get; init; } = new();
        [JsonPropertyName("skip")] public List<string> Skip { get; init; } = new();
    }
}
