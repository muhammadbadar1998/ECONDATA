namespace EconData.Core.Configuration;

/// <summary>
/// The closed vocabularies that used to live in SQLite CHECK constraints. They are validated
/// when the JSON catalog/seed loads, so adding a value is a config change, not a table rebuild.
/// </summary>
public static class Vocabulary
{
    public static IReadOnlySet<string> EntityTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "country", "aggregate", "region", "custom", "commodity",
    };

    public static IReadOnlySet<string> Categories { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "historical", "forecast", "commodity", "inventory",
    };

    public static IReadOnlySet<string> Frequencies { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Annual", "Quarterly", "Monthly", "Weekly", "Daily",
    };

    public static IReadOnlySet<string> Providers { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "WB", "OECD", "IMF", "Eurostat", "FRED", "EIA",
    };

    public static IReadOnlySet<string> Aggregations { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "none", "sum", "mean",
    };
}
