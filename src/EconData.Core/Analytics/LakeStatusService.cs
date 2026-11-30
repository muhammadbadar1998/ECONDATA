using EconData.Core.Lake;
using NLog;

namespace EconData.Core.Analytics;

/// <summary>
/// Aggregates bronze/silver state for the Lake page, the REST endpoint, and the CLI.
/// Every count comes from the files on disk, so a fresh install reports empty tiers
/// rather than failing.
/// </summary>
public sealed class LakeStatusService
{
    private readonly LakePaths _paths;
    private readonly ILogger _logger;

    public LakeStatusService(LakePaths paths, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(logger);
        _paths = paths;
        _logger = logger;
    }

    public async Task<LakeStatus> GetAsync(CancellationToken cancellationToken = default)
    {
        var bronze = await BronzeAsync(cancellationToken).ConfigureAwait(false);
        var silverTier = new SilverTier(_paths, _logger);
        var partitions = await silverTier.RowCountsAsync(cancellationToken).ConfigureAwait(false);
        var silver = Silver(partitions);

        return new LakeStatus(
            Directory: _paths.LakeDir,
            Bronze: bronze,
            Silver: silver,
            Partitions: partitions);
    }

    private async Task<TierStatus> BronzeAsync(CancellationToken cancellationToken)
    {
        var bronze = new BronzeTier(_paths, _logger);
        var counts = await bronze.RowCountsAsync(cancellationToken).ConfigureAwait(false);
        var files = Files(_paths.BronzeDir);
        var bytes = files.Sum(f => new FileInfo(f).Length);
        var newest = files.Select(f => File.GetLastWriteTimeUtc(f)).DefaultIfEmpty().Max();
        var metrics = files
            .Select(f => Path.GetFileName(Path.GetDirectoryName(f)))
            .Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.Ordinal)
            .Count();
        var rows = counts.Values.Sum();

        return new TierStatus(
            Tier: "bronze",
            Present: rows > 0,
            Rows: rows,
            Files: files.Count,
            Bytes: bytes,
            Newest: files.Count > 0 ? newest.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) : null,
            Detail: rows > 0 ? $"{metrics} metrics" : "not built yet");
    }

    private TierStatus Silver(IReadOnlyDictionary<string, long> counts)
    {
        var files = Files(_paths.SilverDir);
        var bytes = files.Sum(f => new FileInfo(f).Length);
        var newest = files.Select(f => File.GetLastWriteTimeUtc(f)).DefaultIfEmpty().Max();

        return new TierStatus(
            Tier: "silver",
            Present: counts.Count > 0,
            Rows: counts.Values.Sum(),
            Files: files.Count,
            Bytes: bytes,
            Newest: files.Count > 0 ? newest.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) : null,
            Detail: counts.Count > 0 ? $"{counts.Count} partitions" : "not built yet");
    }

    private static List<string> Files(string dir)
        => Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*.parquet", SearchOption.AllDirectories).ToList()
            : new List<string>();
}
