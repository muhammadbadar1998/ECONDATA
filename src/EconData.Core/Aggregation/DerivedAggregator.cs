using EconData.Core.Configuration;
using EconData.Core.Data;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Core.Aggregation;

public sealed record DerivedResult(int RowsWritten, IReadOnlyList<string> Metrics);

public sealed class DerivedAggregator : IDerivedAggregator
{
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseLoader _loader;
    private readonly ILogger _logger;

    public DerivedAggregator(SqliteConnectionFactory factory, DatabaseLoader loader, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(logger);
        _factory = factory;
        _loader = loader;
        _logger = logger;
    }

    public DerivedResult Aggregate(
        IReadOnlyList<string> metricCodes,
        IReadOnlyList<MetricRecord> metrics,
        IReadOnlyDictionary<string, int> metricIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metricCodes);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(metricIds);

        var metricByCode = metrics.ToDictionary(m => m.MetricCode, StringComparer.Ordinal);
        var totalRows = 0;
        var done = new List<string>();

        using var connection = _factory.Open();

        foreach (var code in metricCodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!metricByCode.TryGetValue(code, out var m) || !metricIds.TryGetValue(code, out var metricId))
            {
                continue;
            }

            if (!string.Equals(m.AggregationMethod, "sum", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(m.AggregationMethod, "mean", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var method = m.AggregationMethod.ToLowerInvariant();
            var rows = Compute(metricId, method, m.BaseUnit, connection);
            var written = _loader.UpsertDerivedObservations(metricId, rows);
            totalRows += written;
            done.Add(code);
            _logger.Info("Derived aggregation for '{Metric}': {Rows} rows.", code, written);
        }

        return new DerivedResult(totalRows, done);
    }

    private static List<object?[]> Compute(
        int metricId,
        string method,
        string unit,
        SqliteConnection connection)
    {
        var rows = new List<object?[]>();
        var mean = string.Equals(method, "mean", StringComparison.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = AggregationSql.Build(mean, "@metric");
        command.Parameters.AddWithValue("@metric", metricId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new object?[]
            {
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetDouble(3),
                unit,
                mean ? "mean" : "sum",
                reader.GetInt32(5),
                reader.GetInt32(4),
            });
        }

        return rows;
    }
}
