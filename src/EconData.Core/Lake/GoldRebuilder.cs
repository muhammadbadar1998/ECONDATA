using EconData.Core.Configuration;
using EconData.Core.Entities;
using NLog;

namespace EconData.Core.Lake;

/// <summary>Counts written by a reconcile build, plus the partitions that were requested.</summary>
public sealed record GoldRebuildResult(
    IReadOnlyDictionary<string, long> Counts,
    int Partitions,
    long Total);

/// <summary>A reconcile build whose per-metric counts did not match silver.</summary>
public sealed class GoldRebuildException : Exception
{
    public GoldRebuildException(string message, IReadOnlyList<string> mismatches)
        : base(message)
        => Mismatches = mismatches;

    public IReadOnlyList<string> Mismatches { get; }
}

/// <summary>
/// Reconciles gold from silver into a staging file, validates per-metric counts, then
/// swaps atomically. Removed observations and derived rows cannot survive, and a failed
/// build never touches the live gold file.
/// </summary>
public sealed class GoldRebuilder
{
    private readonly LakePaths _lake;
    private readonly string _schemaPath;
    private readonly ILogger _logger;

    public GoldRebuilder(LakePaths lake, string schemaPath, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(lake);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaPath);
        ArgumentNullException.ThrowIfNull(logger);
        _lake = lake;
        _schemaPath = schemaPath;
        _logger = logger;
    }

    public async Task<GoldRebuildResult> RebuildAsync(
        EntitySeed seed,
        MetricsCatalog catalog,
        SilverTier silver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(silver);

        _lake.EnsureDirectories();
        var swept = _lake.SweepStaleStageFiles();
        if (swept > 0)
        {
            _logger.Info("Removed {Count} stale gold stage file(s).", swept);
        }

        var partitions = silver.Partitions();
        if (partitions.Count == 0)
        {
            throw new InvalidOperationException("No silver partitions found. Run `extract --silver` first.");
        }

        var stagePath = Path.Combine(_lake.GoldDir, $"econdata.rebuild.{Guid.NewGuid():N}.duckdb");
        try
        {
            var stage = new GoldTier(stagePath, _schemaPath, _logger);
            var counts = await stage.RebuildFromSilverAsync(seed, catalog, silver, partitions, cancellationToken)
                .ConfigureAwait(false);

            var mismatches = new List<string>();
            var silverCounts = await silver.RowCountsAsync(cancellationToken).ConfigureAwait(false);
            foreach (var code in partitions)
            {
                var expected = silverCounts.TryGetValue(code, out var rows) ? rows : 0;
                var actual = counts.TryGetValue(code, out var written) ? written : 0;
                if (expected != actual)
                {
                    mismatches.Add($"{code}: silver={expected}, gold={actual}");
                }
            }

            if (mismatches.Count > 0)
            {
                throw new GoldRebuildException(
                    "Rebuild validation failed; the live gold file was not swapped. Mismatched metrics: "
                        + string.Join(", ", mismatches),
                    mismatches);
            }

            var total = counts.Values.Sum();
            File.Move(stagePath, _lake.GoldPath, overwrite: true);
            DeleteSidecar(_lake.GoldPath + ".wal");
            _logger.Info(
                "Gold reconciled from {Partitions} silver partitions: {Total} observations.",
                counts.Count,
                total);
            return new GoldRebuildResult(counts, counts.Count, total);
        }
        finally
        {
            DeleteSidecar(stagePath);
            DeleteSidecar(stagePath + ".wal");
        }
    }

    private static void DeleteSidecar(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
