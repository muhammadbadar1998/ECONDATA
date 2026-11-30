using EconData.Core.Configuration;

namespace EconData.Core.Cli;

/// <summary>
/// Resolves the metric set for a pipeline run. <c>all</c>/empty means the catalog; a list is
/// filtered to known codes and de-duplicated. Both the CLI and the Web job executor use this,
/// so "no valid metrics" behaves the same everywhere.
/// </summary>
public static class PipelineSelection
{
    public static IReadOnlyList<string> Resolve(MetricsCatalog catalog, IReadOnlyList<string>? requested)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (requested is null || requested.Count == 0)
        {
            return catalog.Codes;
        }

        return requested
            .Where(code => !string.IsNullOrWhiteSpace(code) && catalog.Get(code) is not null)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public static IReadOnlyList<string> Parse(string? metricsOption, MetricsCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var trimmed = metricsOption?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)
            || string.Equals(trimmed, "all", StringComparison.OrdinalIgnoreCase))
        {
            return catalog.Codes;
        }

        return Resolve(
            catalog,
            trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
