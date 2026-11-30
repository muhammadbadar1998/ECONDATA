using System.Globalization;
using EconData.Core.Configuration;
using EconData.Core.Extraction;

namespace EconData.Web.Tests.ChatEvals;

/// <summary>
/// The pinned 4-entity x 4-metric x 5-year universe used by the golden chat cases.
/// Returned through the production <see cref="ISeriesSource"/> seam so the real pipeline
/// seeds entities, metrics, sources, and observations.
/// </summary>
public sealed class ChatEvalSeededSource : ISeriesSource
{
    private static readonly string[] Periods = { "2020", "2021", "2022", "2023", "2024" };

    private static readonly IReadOnlyDictionary<string, string> EntityNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["USA"] = "United States",
        ["DEU"] = "Germany",
        ["FRA"] = "France",
        ["JPN"] = "Japan",
    };

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, double[]>> Values =
        new Dictionary<string, IReadOnlyDictionary<string, double[]>>(StringComparer.Ordinal)
        {
            ["gdp_usd"] = new Dictionary<string, double[]>(StringComparer.Ordinal)
            {
                ["USA"] = new double[] { 10000, 11000, 12000, 13000, 14000 },
                ["DEU"] = new double[] { 5000, 5500, 6000, 7000, 8000 },
                ["FRA"] = new double[] { 4000, 4300, 4600, 5000, 7000 },
                ["JPN"] = new double[] { 3000, 3500, 4000, 5000, 6000 },
            },
            ["inflation_cpi"] = new Dictionary<string, double[]>(StringComparer.Ordinal)
            {
                ["USA"] = new[] { 1.0, 2.0, 3.0, 4.0, 3.5 },
                ["DEU"] = new[] { 0.5, 1.5, 2.5, 3.0, 2.5 },
                ["FRA"] = new[] { 0.2, 1.0, 1.8, 2.2, 2.0 },
                ["JPN"] = new[] { 0.1, 0.5, 0.8, 1.2, 1.0 },
            },
            ["population"] = new Dictionary<string, double[]>(StringComparer.Ordinal)
            {
                ["USA"] = new double[] { 350, 360, 370, 380, 400 },
                ["DEU"] = new double[] { 90, 92, 94, 97, 100 },
                ["FRA"] = new double[] { 70, 72, 74, 77, 80 },
                ["JPN"] = new double[] { 110, 112, 115, 118, 120 },
            },
            ["unemployment_rate"] = new Dictionary<string, double[]>(StringComparer.Ordinal)
            {
                ["USA"] = new[] { 3.5, 4.0, 3.8, 3.6, 4.0 },
                ["DEU"] = new[] { 4.0, 4.5, 4.6, 4.8, 5.0 },
                ["FRA"] = new[] { 7.5, 7.2, 7.1, 7.0, 7.0 },
                ["JPN"] = new[] { 2.8, 2.7, 2.6, 2.5, 2.5 },
            },
        };

    public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
        string metricCode,
        MetricsCatalog catalog,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Values.TryGetValue(metricCode, out var byEntity))
        {
            return Task.FromResult<IReadOnlyList<RawSeries>>(Array.Empty<RawSeries>());
        }

        var series = byEntity
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new RawSeries(
                new Dictionary<string, string>(StringComparer.Ordinal) { ["country"] = entry.Key },
                Periods,
                entry.Value.Select(value => value.ToString("G", CultureInfo.InvariantCulture)).ToList(),
                EntityNames[entry.Key]))
            .ToList();
        return Task.FromResult<IReadOnlyList<RawSeries>>(series);
    }
}
