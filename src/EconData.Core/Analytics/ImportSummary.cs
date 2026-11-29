namespace EconData.Core.Analytics;

/// <summary>
/// Result of an <c>import-from-sqlite</c> run. Counts are source (SQLite) vs gold,
/// compared on natural-key sets so a re-run of an idempotent import still matches.
/// </summary>
public sealed record ImportSummary(
    int EntitiesSource,
    int EntitiesGold,
    int MetricsSource,
    int MetricsGold,
    int SourcesSource,
    int SourcesGold,
    int ObservationsSource,
    int ObservationsGold,
    IReadOnlyList<string> MismatchKeys,
    bool DryRun = false)
{
    public int AliasesSource { get; init; }
    public int AliasesGold { get; init; }
    public int MembershipsSource { get; init; }
    public int MembershipsGold { get; init; }
    public int SynonymsSource { get; init; }
    public int SynonymsGold { get; init; }
    public int DerivedSource { get; init; }
    public int DerivedGold { get; init; }
    public int RunsSource { get; init; }
    public int RunsGold { get; init; }

    public bool EntitiesMatch => EntitiesSource == EntitiesGold;
    public bool MetricsMatch => MetricsSource == MetricsGold;
    public bool SourcesMatch => SourcesSource == SourcesGold;
    public bool ObservationsMatch => ObservationsSource == ObservationsGold;
    public bool AliasesMatch => AliasesSource == AliasesGold;
    public bool MembershipsMatch => MembershipsSource == MembershipsGold;
    public bool SynonymsMatch => SynonymsSource == SynonymsGold;
    public bool DerivedMatch => DerivedSource == DerivedGold;
    public bool RunsMatch => RunsSource == RunsGold;

    public bool IsMatch => EntitiesMatch && MetricsMatch && SourcesMatch && ObservationsMatch
        && AliasesMatch && MembershipsMatch && SynonymsMatch && DerivedMatch && RunsMatch;
}
