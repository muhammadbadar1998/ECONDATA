namespace EconData.Core.Cli;

/// <summary>
/// Which lake tiers a run writes. SQLite (<c>output/econdata.db</c>) is the serving store and
/// is written independently via <c>loadToDb</c>; the lake keeps only Parquet staging tiers.
/// </summary>
public sealed record PipelineTiers(bool Bronze, bool Silver)
{
    /// <summary>No lake tiers: only SQLite is written.</summary>
    public static PipelineTiers None { get; } = new(false, false);

    /// <summary>Both Parquet staging tiers.</summary>
    public static PipelineTiers All { get; } = new(true, true);

    /// <summary>Compact form for the run audit row and UI, e.g. <c>B/S</c>.</summary>
    public string Label
    {
        get
        {
            var parts = new List<string>(2);
            if (Bronze)
            {
                parts.Add("B");
            }

            if (Silver)
            {
                parts.Add("S");
            }

            return string.Join("/", parts);
        }
    }
}
