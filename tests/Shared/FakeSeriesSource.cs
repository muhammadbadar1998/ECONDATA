using EconData.Core.Configuration;
using EconData.Core.Extraction;

namespace EconData.TestSupport;

/// <summary>
/// Deterministic <see cref="ISeriesSource"/> used by pipeline, lake, and analytics tests.
/// Defaults to the USA 2022–2024 fixture the suite has always used.
/// </summary>
public sealed class FakeSource : ISeriesSource
{
    private readonly IReadOnlyList<RawSeries> _series;

    public FakeSource(IReadOnlyList<RawSeries>? series = null)
        => _series = series ?? new[] { Default };

    public static RawSeries Default { get; } = new(
        new Dictionary<string, string> { ["country"] = "USA" },
        new[] { "2022", "2023", "2024" },
        new[] { "100", "200", "300" },
        "United States");

    public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
        string metricCode,
        MetricsCatalog catalog,
        int limit = 1000,
        CancellationToken cancellationToken = default)
        => Task.FromResult(_series);
}
