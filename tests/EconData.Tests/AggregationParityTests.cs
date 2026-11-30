using System.Globalization;
using DuckDB.NET.Data;
using EconData.Core.Aggregation;
using Microsoft.Data.Sqlite;

namespace EconData.Tests;

/// <summary>
/// Runs the shared derived-aggregation SQL on SQLite and DuckDB over the same fixture,
/// including the 50% coverage boundary, and requires identical rows.
/// </summary>
public class AggregationParityTests : IDisposable
{
    private readonly TempStore _store = new();

    public void Dispose()
    {
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    private static void Seed(System.Data.Common.DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE dbe_observations (
                metric_id INTEGER, entity_id INTEGER, start_date TEXT, end_date TEXT, val REAL);
            CREATE TABLE dbe_entity_membership (
                aggregate_entity_id INTEGER, member_entity_id INTEGER);
            INSERT INTO dbe_entity_membership VALUES (10, 1), (10, 2), (10, 3), (10, 4);
            INSERT INTO dbe_observations VALUES
                (7, 1, '2020-01-01', '2020-12-31', 10),
                (7, 2, '2020-01-01', '2020-12-31', 20),
                (7, 3, '2019-01-01', '2019-12-31', 30),
                (7, 4, '2019-01-01', '2019-12-31', 40),
                (7, 1, '2021-01-01', '2021-12-31', 50);
            """;
        command.ExecuteNonQuery();
    }

    private static List<string> Run(System.Data.Common.DbConnection connection, string metricPlaceholder, bool mean, params object[] metricValues)
    {
        using var command = connection.CreateCommand();
        command.CommandText = AggregationSql.Build(mean, metricPlaceholder);
        foreach (var value in metricValues)
        {
            var parameter = command.CreateParameter();
            if (metricPlaceholder.StartsWith('@'))
            {
                parameter.ParameterName = metricPlaceholder;
            }

            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(string.Join("\u001f",
                Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture),
                reader.GetString(1),
                reader.GetString(2),
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture)));
        }

        rows.Sort(StringComparer.Ordinal);
        return rows;
    }

    [Fact]
    public void SumAndMeanMatchOnBothStoresIncludingCoverageBoundary()
    {
        var sqlitePath = _store.PathFor("agg.db");
        using (var sqlite = new SqliteConnection($"Data Source={sqlitePath}"))
        {
            sqlite.Open();
            Seed(sqlite);

            var sum = Run(sqlite, "@metric", mean: false, 7);
            Assert.Equal(new[]
            {
                "10\u001f2019-01-01\u001f2019-12-31\u001f70\u001f2\u001f4",
                "10\u001f2020-01-01\u001f2020-12-31\u001f30\u001f2\u001f4",
            }, sum);

            var mean = Run(sqlite, "@metric", mean: true, 7);
            Assert.Equal(new[]
            {
                "10\u001f2019-01-01\u001f2019-12-31\u001f35\u001f2\u001f4",
                "10\u001f2020-01-01\u001f2020-12-31\u001f15\u001f2\u001f4",
            }, mean);

            var duckPath = _store.PathFor("agg.duckdb");
            using (var duck = new DuckDBConnection($"Data Source={duckPath}"))
            {
                duck.Open();
                Seed(duck);

                Assert.Equal(sum, Run(duck, "?", mean: false, 7, 7));
                Assert.Equal(mean, Run(duck, "?", mean: true, 7, 7));
            }
        }
    }
}
