using EconData.Core.Configuration;

namespace EconData.Core.Extraction;

/// <summary>Routes a metric to its provider source: FRED, EIA, or DBnomics.</summary>
public sealed class CompositeSeriesSource : ISeriesSource
{
    private readonly DBnomicsExtractor _dbnomics;
    private readonly FredExtractor _fred;
    private readonly EiaExtractor _eia;

    public CompositeSeriesSource(DBnomicsExtractor dbnomics, FredExtractor fred, EiaExtractor eia)
    {
        ArgumentNullException.ThrowIfNull(dbnomics);
        ArgumentNullException.ThrowIfNull(fred);
        ArgumentNullException.ThrowIfNull(eia);
        _dbnomics = dbnomics;
        _fred = fred;
        _eia = eia;
    }

    public Task<IReadOnlyList<RawSeries>> FetchMetricSeriesAsync(
        string metricCode,
        MetricsCatalog catalog,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var metric = catalog.Get(metricCode)
            ?? throw new ArgumentException($"Unknown metric code: '{metricCode}'.", nameof(metricCode));

        return metric.Provider switch
        {
            "FRED" => _fred.FetchMetricSeriesAsync(metricCode, catalog, limit, cancellationToken),
            "EIA" => _eia.FetchMetricSeriesAsync(metricCode, catalog, limit, cancellationToken),
            _ => _dbnomics.FetchMetricSeriesAsync(metricCode, catalog, limit, cancellationToken),
        };
    }
}
