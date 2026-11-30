using System.Text.Json;
using System.Text.Json.Serialization;
using EconData.Core.Serialization;
using EconData.Core.Transform;

namespace EconData.Core.Configuration;

/// <summary>The metric catalog loaded from <c>config/metrics.json</c>, keyed by metric code.</summary>
public sealed class MetricsCatalog
{
    private readonly Dictionary<string, MetricDefinition> _byCode;

    public PipelineSettings Settings { get; }
    public IReadOnlyDictionary<string, MetricDefinition> ByCode => _byCode;
    public IReadOnlyList<string> Codes { get; }

    private MetricsCatalog(PipelineSettings settings, IEnumerable<MetricDefinition> metrics)
    {
        Settings = settings;
        _byCode = new Dictionary<string, MetricDefinition>(StringComparer.Ordinal);
        foreach (var metric in metrics)
        {
            _byCode[metric.MetricCode] = metric;
        }

        Codes = _byCode.Keys.ToList();
    }

    public MetricDefinition? Get(string metricCode)
        => _byCode.TryGetValue(metricCode, out var metric) ? metric : null;

    public static MetricsCatalog Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Metrics config not found: {path}", path);
        }

        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<MetricsConfigFile>(stream, JsonDefaults.Options)
                   ?? throw new InvalidDataException($"Metrics config is empty or invalid: {path}");
        Validate(file.Metrics);
        return new MetricsCatalog(file.Settings, file.Metrics);
    }

    /// <summary>Rejects catalog combinations that cannot be fetched or resolved consistently.</summary>
    internal static void Validate(IEnumerable<MetricDefinition> metrics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var metric in metrics)
        {
            if (string.IsNullOrWhiteSpace(metric.MetricCode))
            {
                throw new InvalidDataException("Metric entry has an empty metric_code.");
            }

            if (!seen.Add(metric.MetricCode))
            {
                throw new InvalidDataException($"Duplicate metric_code '{metric.MetricCode}'.");
            }

            Require(metric, metric.MetricName, "metric_name");
            Require(metric, metric.Provider, "provider");
            Require(metric, metric.Dataset, "dataset");
            Require(metric, metric.IndicatorCode, "indicator_code");
            Require(metric, metric.Unit, "unit");

            if (!Vocabulary.Providers.Contains(metric.Provider))
            {
                throw new InvalidDataException(
                    $"Metric '{metric.MetricCode}' has invalid provider '{metric.Provider}'. " +
                    $"Expected one of: {string.Join(", ", Vocabulary.Providers)}.");
            }

            if (!Vocabulary.Categories.Contains(metric.Category))
            {
                throw new InvalidDataException(
                    $"Metric '{metric.MetricCode}' has invalid category '{metric.Category}'. " +
                    $"Expected one of: {string.Join(", ", Vocabulary.Categories)}.");
            }

            if (!Vocabulary.Frequencies.Contains(metric.Frequency))
            {
                throw new InvalidDataException(
                    $"Metric '{metric.MetricCode}' has invalid frequency '{metric.Frequency}'. " +
                    $"Expected one of: {string.Join(", ", Vocabulary.Frequencies)}.");
            }

            if (metric.EntityType is not ("country" or "commodity"))
            {
                throw new InvalidDataException(
                    $"Metric '{metric.MetricCode}' has invalid entity_type '{metric.EntityType}' (expected country or commodity).");
            }

            if (!Vocabulary.Aggregations.Contains(metric.Aggregation))
            {
                throw new InvalidDataException(
                    $"Metric '{metric.MetricCode}' has invalid aggregation '{metric.Aggregation}'. " +
                    $"Expected one of: {string.Join(", ", Vocabulary.Aggregations)}.");
            }

            var hasFixedEntity = !string.IsNullOrWhiteSpace(metric.FixedEntityCode);
            var hasEntityDimension = !string.IsNullOrWhiteSpace(metric.EntityDimension);
            if (hasFixedEntity && hasEntityDimension)
            {
                throw new InvalidDataException(
                    $"Metric '{metric.MetricCode}' sets both fixed_entity_code and entity_dimension.");
            }

            if (metric.DimensionFilters.Count > 0 && metric.Provider is "FRED" or "EIA")
            {
                throw new InvalidDataException(
                    $"Metric '{metric.MetricCode}' declares dimension_filters for provider '{metric.Provider}', which fetches by series id.");
            }

            if (!string.IsNullOrWhiteSpace(metric.UnitNormalization))
            {
                try
                {
                    UnitNormalizer.Normalize(1, metric.UnitNormalization);
                }
                catch (UnitNormalizationException ex)
                {
                    throw new InvalidDataException(
                        $"Metric '{metric.MetricCode}' has invalid unit_normalization '{metric.UnitNormalization}': {ex.Message}");
                }
            }
        }
    }

    private static void Require(MetricDefinition metric, string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException(
                $"Metric '{metric.MetricCode}' is missing required field '{field}'.");
        }
    }

    private sealed class MetricsConfigFile
    {
        [JsonPropertyName("pipeline_settings")] public PipelineSettings Settings { get; init; } = new();
        [JsonPropertyName("metrics")] public List<MetricDefinition> Metrics { get; init; } = new();
    }
}
