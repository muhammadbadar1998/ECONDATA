using System.Globalization;
using EconData.Core.Analytics;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using Microsoft.Data.Sqlite;
using NLog;
using Xunit;

namespace EconData.Tests;

public class AnalyticsServiceTests : IDisposable
{
    private static readonly string[] DatabaseFileSuffixes = { "", "-wal", "-shm" };

    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly AnalyticsService _analytics;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public AnalyticsServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "econdata-run-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new SqliteConnectionFactory(_dbPath);
        _analytics = new AnalyticsService(_factory);

        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var source = new FakeSource();
        var runner = new PipelineRunner(
            catalog,
            seed,
            _factory,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            source,
            _logger);

        runner.RunAsync(new[] { "gdp_usd" }, loadToDb: true).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        foreach (var suffix in DatabaseFileSuffixes)
        {
            var path = _dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void GetMetricCoverage_ReturnsNineMetrics_GdpUsdHasYearRange()
    {
        var coverage = _analytics.GetMetricCoverage();

        Assert.Equal(MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")).Codes.Count, coverage.Count);
        var gdpUsd = coverage.FirstOrDefault(c => c.MetricCode == "gdp_usd");
        Assert.NotNull(gdpUsd);
        Assert.NotNull(gdpUsd!.MinPeriod);
        Assert.NotNull(gdpUsd.MaxPeriod);
        Assert.Equal("2022-01-01", gdpUsd.MinPeriod);
        Assert.Equal("2024-01-01", gdpUsd.MaxPeriod);
        Assert.Equal(1, gdpUsd.EntityCount);
        Assert.Equal(3, gdpUsd.ObservationCount);

        // Other metrics have no observations
        foreach (var row in coverage.Where(c => c.MetricCode != "gdp_usd"))
        {
            Assert.Null(row.MinPeriod);
            Assert.Null(row.MaxPeriod);
            Assert.Equal(0, row.EntityCount);
            Assert.Equal(0, row.ObservationCount);
        }
    }

    [Fact]
    public void GetSeries_UsaGdpUsd_ReturnsThreePoints()
    {
        var series = _analytics.GetSeries("USA", "gdp_usd");

        Assert.Equal(3, series.Count);
        Assert.Equal(100.0, series[0].Value);
        Assert.Equal(200.0, series[1].Value);
        Assert.Equal(300.0, series[2].Value);
        Assert.Equal("2022-01-01", series[0].Period);
        Assert.Equal("2023-01-01", series[1].Period);
        Assert.Equal("2024-01-01", series[2].Period);
    }

    [Fact]
    public void GetSeriesForEntities_EmptyEntityList_ReturnsEmpty()
    {
        Assert.Empty(_analytics.GetSeriesForEntities("gdp_usd", Array.Empty<string>()));
    }

    [Fact]
    public void GetSeriesForEntities_ReturnsPointsForEachEntity()
    {
        var series = _analytics.GetSeriesForEntities("gdp_usd", new[] { "USA", "DEU" });

        Assert.Equal(3, series.Count);
        Assert.All(series, point => Assert.Equal("USA", point.EntityCode));
    }

    [Fact]
    public void LatestRule_AgreesWithViewWhenRawAndDerivedTie()
    {
        using (var connection = _factory.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val)
                SELECT m.metric_id, e.entity_id, s.source_id, d.start_date, d.end_date, 12345.0
                FROM dbe_derived_observations d
                JOIN dbe_metrics m ON m.metric_id = d.metric_id
                JOIN dbe_entities e ON e.entity_id = d.entity_id
                JOIN dbe_sources s ON s.metric_id = m.metric_id
                WHERE m.metric_code = 'gdp_usd' AND e.entity_code = 'OECD'
                ORDER BY d.start_date DESC
                LIMIT 1;
                """;
            command.ExecuteNonQuery();
        }

        var row = Assert.Single(_analytics.GetLatestSnapshot("OECD", "gdp_usd", null, 10));

        using var check = _factory.Open();
        using var view = check.CreateCommand();
        view.CommandText = "SELECT value, source_kind FROM v_latest_metrics_snapshot WHERE country_code = 'OECD' AND metric_code = 'gdp_usd';";
        using var reader = view.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(12345.0, reader.GetDouble(0));
        Assert.Equal("raw", reader.GetString(1));
        Assert.Equal(reader.GetDouble(0), row.Value);
        Assert.Equal(reader.GetString(1), row.SourceKind);
    }

    [Fact]
    public void FilteredEntitiesPlan_UsesTheEntityIndex()
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + AnalyticsService.EntitiesSql("E0001", null).TrimEnd(';');
        command.Parameters.AddWithValue("@q", "E0001");
        command.Parameters.AddWithValue("@limit", 10);
        using var reader = command.ExecuteReader();
        var details = new List<string>();
        while (reader.Read())
        {
            details.Add(reader.GetString(3));
        }

        Assert.Contains(details, detail => detail.Contains("idx_dbe_observations_entity", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnfilteredSnapshotPlan_DoesNotScanTheGlobalView()
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + AnalyticsService.UnfilteredLatestSnapshotSql(null).TrimEnd(';');
        command.Parameters.AddWithValue("@limit", 200);
        using var reader = command.ExecuteReader();
        var details = new List<string>();
        while (reader.Read())
        {
            details.Add(reader.GetString(3));
        }

        Assert.DoesNotContain(details, detail => detail.Contains("v_observations_all", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnfilteredSnapshot_MatchesLatestView()
    {
        var rows = _analytics.GetLatestSnapshot(null, null, null, 1000);
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT country_code, metric_code, value, period, source_kind
            FROM v_latest_metrics_snapshot
            ORDER BY country_code, metric_code
            LIMIT 1000;
            """;
        using var reader = command.ExecuteReader();
        var expected = new List<(string Country, string Metric, double Value, string Period, string SourceKind)>();
        while (reader.Read())
        {
            expected.Add((reader.GetString(0), reader.GetString(1), reader.GetDouble(2), reader.GetString(3), reader.GetString(4)));
        }

        var actual = rows.Select(row => (row.CountryCode, row.MetricCode, row.Value, row.Period, row.SourceKind)).ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GetSeriesForEntities_LabelsDerivedAggregateRows()
    {
        var series = _analytics.GetSeriesForEntities("gdp_usd", new[] { "OECD" });

        Assert.NotEmpty(series);
        Assert.All(series, point => Assert.Equal("derived", point.SourceKind));
    }

    [Fact]
    public void RankEntities_BreaksValueTiesByEntityCode()
    {
        InsertEntityWithObservation("AAA", "Alpha", "country", isAggregate: false, 300);
        InsertEntityWithObservation("BBB", "Beta", "country", isAggregate: false, 300);

        var rows = _analytics.RankEntities("gdp_usd", "desc", 10);

        var tied = rows.Where(row => row.Value == 300).Select(row => row.CountryCode).ToList();
        Assert.Equal(new[] { "AAA", "BBB", "USA" }, tied);
    }

    [Fact]
    public void GetRanking_BreaksValueTiesByEntityCode()
    {
        InsertEntityWithObservation("ZZZ", "Zeta", "country", isAggregate: false, 500);
        InsertEntityWithObservation("AAA", "Alpha", "country", isAggregate: false, 500);

        var rows = _analytics.GetRanking("gdp_usd", "2024-01-01", "desc", 10);

        var tied = rows.Where(row => row.Value == 500).Select(row => row.EntityCode).ToList();
        Assert.Equal(new[] { "AAA", "ZZZ" }, tied);
    }

    [Fact]
    public void GetSeries_BreaksSameDateTiesBySourceKind()
    {
        InsertObservationForExistingEntity("OECD", "2024-01-01", 1);

        var series = _analytics.GetSeries("OECD", "gdp_usd");

        var sameDate = series.Where(point => point.Period == "2024-01-01").Select(point => point.SourceKind).ToList();
        Assert.Equal(new[] { "derived", "raw" }, sameDate);
    }

    [Fact]
    public void RankEntities_OrdersByValueExcludingAggregatesAndPlaceholders()
    {
        InsertEntityWithObservation("ZZAGG", "Test Aggregate", "aggregate", isAggregate: true, 9999);
        // Unnamed placeholder rows (name == code) in the seed are World Bank aggregates.
        InsertEntityWithObservation("ZPH", "ZPH", "country", isAggregate: false, 8888);

        var descending = _analytics.RankEntities("gdp_usd", "desc", 10);
        var ascending = _analytics.RankEntities("gdp_usd", "asc", 10);

        Assert.Single(descending);
        Assert.Equal("USA", descending[0].CountryCode);
        Assert.Equal(300.0, descending[0].Value);
        Assert.Equal("USA", ascending[0].CountryCode);
        Assert.DoesNotContain(descending, row => row.CountryCode is "ZZAGG" or "ZPH");
    }

    private void InsertEntityWithObservation(string entityCode, string entityName, string entityType, bool isAggregate, double value)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_entities (entity_code, entity_name, entity_type, is_aggregate)
            VALUES (@code, @name, @type, @aggregate);
            INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val)
            SELECT m.metric_id, e.entity_id, s.source_id, '2024-01-01', '2024-12-31', @value
            FROM dbe_metrics m, dbe_entities e, dbe_sources s
            WHERE m.metric_code = 'gdp_usd' AND e.entity_code = @code AND s.metric_id = m.metric_id;
            """;
        command.Parameters.AddWithValue("@code", entityCode);
        command.Parameters.AddWithValue("@name", entityName);
        command.Parameters.AddWithValue("@type", entityType);
        command.Parameters.AddWithValue("@aggregate", isAggregate ? 1 : 0);
        command.Parameters.AddWithValue("@value", value);
        command.ExecuteNonQuery();
    }

    private void InsertObservationForExistingEntity(string entityCode, string startDate, double value)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val)
            SELECT m.metric_id, e.entity_id, s.source_id, @start, @start, @value
            FROM dbe_metrics m, dbe_entities e, dbe_sources s
            WHERE m.metric_code = 'gdp_usd' AND e.entity_code = @code AND s.metric_id = m.metric_id;
            """;
        command.Parameters.AddWithValue("@code", entityCode);
        command.Parameters.AddWithValue("@start", startDate);
        command.Parameters.AddWithValue("@value", value);
        command.ExecuteNonQuery();
    }

    [Fact]
    public void GetLatestSnapshot_UsaGdpUsd_ReturnsLatestValue300()
    {
        var snapshot = _analytics.GetLatestSnapshot("USA", "gdp_usd", null, 10);

        Assert.Single(snapshot);
        Assert.Equal(300.0, snapshot[0].Value);
        Assert.Equal("USA", snapshot[0].CountryCode);
        Assert.Equal("gdp_usd", snapshot[0].MetricCode);
    }

    [Fact]
    public void GetEntities_ReturnsSeedEntitiesAndFilters()
    {
        var all = _analytics.GetEntities(null, null, 1000);
        Assert.Equal(EntitySeed.Load(TestPaths.ConfigFile("entities.json")).Entities.Count, all.Count);

        var usa = _analytics.GetEntities("CHN", null, 10);
        Assert.Single(usa);
        Assert.Equal("CHN", usa[0].EntityCode);

        var countryType = _analytics.GetEntities(null, "country", 1000);
        Assert.All(countryType, e => Assert.Equal("country", e.EntityType));
    }

    [Fact]
    public void GetRuns_ReturnsOneSuccessRun()
    {
        var runs = _analytics.GetRuns(50);

        Assert.Single(runs);
        Assert.Equal("SUCCESS", runs[0].Status);
        Assert.Equal(1, runs[0].MetricsExtracted);
        Assert.Equal(3, runs[0].ObservationsUpserted);
    }

    [Fact]
    public void GetLatestSnapshot_AppliesEntityMetricAndCategoryFilters()
    {
        Assert.Equal(2, _analytics.GetLatestSnapshot(null, "gdp_usd", null, 10).Count);
        Assert.Single(_analytics.GetLatestSnapshot("USA", null, null, 10));
        Assert.Single(_analytics.GetLatestSnapshot("USA", "gdp_usd", "historical", 10));
        Assert.Empty(_analytics.GetLatestSnapshot("USA", "gdp_usd", "missing-category", 10));
    }

    [Fact]
    public void GetLatestSnapshot_UnfilteredAndCategoryOnly_UseTheView()
    {
        Assert.Equal(2, _analytics.GetLatestSnapshot(null, null, null, 100).Count);
        Assert.Equal(2, _analytics.GetLatestSnapshot(null, null, "historical", 100).Count);
        Assert.Empty(_analytics.GetLatestSnapshot(null, null, "missing", 100));
    }

    [Fact]
    public void GetLatestSnapshot_Filtered_PrefersRawOnTie()
    {
        var before = _analytics.GetMetricCoverage().Single(c => c.MetricCode == "gdp_usd");
        InsertDerivedObservation("USA", "gdp_usd", 2024, 400);

        var rows = _analytics.GetLatestSnapshot("USA", "gdp_usd", null, 10);

        var row = Assert.Single(rows);
        Assert.Equal("raw", row.SourceKind);
        Assert.Equal(300, row.Value);

        var after = _analytics.GetMetricCoverage().Single(c => c.MetricCode == "gdp_usd");
        Assert.Equal(before.DerivedEntityCount + 1, after.DerivedEntityCount);
        Assert.Equal(before.DerivedObservationCount + 1, after.DerivedObservationCount);

        var usa = Assert.Single(_analytics.GetEntities("United States", null, 10));
        Assert.Equal(4, usa.ObservationCount);
    }

    private void InsertDerivedObservation(string entityCode, string metricCode, int year, double value)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_derived_observations
                (metric_id, entity_id, start_date, end_date, val, unit, aggregation_method, member_count, covered_count)
            SELECT m.metric_id, e.entity_id, @start, @end, @value, 'USD', 'sum', 1, 1
            FROM dbe_metrics m, dbe_entities e
            WHERE m.metric_code = @metric AND e.entity_code = @entity;
            """;
        command.Parameters.AddWithValue("@start", $"{year}-01-01");
        command.Parameters.AddWithValue("@end", $"{year}-12-31");
        command.Parameters.AddWithValue("@value", value);
        command.Parameters.AddWithValue("@metric", metricCode);
        command.Parameters.AddWithValue("@entity", entityCode);
        command.ExecuteNonQuery();
    }

    [Fact]
    public void GetGrowth_YoY_SkipsInfiniteGrowth()
    {
        InsertObservation("USA", "gdp_usd", 2021, 1e-308);

        var growth = _analytics.GetGrowth("gdp_usd", "USA", "yoy", 10);

        Assert.DoesNotContain(growth, point => point.Period == "2022-01-01");
        Assert.All(growth, point => Assert.True(double.IsFinite(point.GrowthPct)));
    }

    [Fact]
    public void GetGrowth_YoY_SkipsZeroBaseAndUsesSamePeriod()
    {
        InsertObservation("USA", "gdp_usd", 2021, 0);

        var growth = _analytics.GetGrowth("gdp_usd", "USA", "yoy", 10);

        Assert.Equal(2, growth.Count);
        Assert.All(growth, point => Assert.True(double.IsFinite(point.GrowthPct)));
        Assert.DoesNotContain(growth, point => point.Period == "2022-01-01");
    }

    [Fact]
    public void GetGrowth_Cagr_UsesPositiveEndpointsAndOmitsUndefined()
    {
        var cagr = _analytics.GetGrowth("gdp_usd", "USA", "cagr", 10);

        Assert.Single(cagr);
        Assert.True(double.IsFinite(cagr[0].GrowthPct));
        Assert.Equal("2024-01-01", cagr[0].Period);

        InsertObservation("USA", "gdp_usd", 2021, 0);
        Assert.Empty(_analytics.GetGrowth("gdp_usd", "USA", "cagr", 10));
    }

    [Fact]
    public void GetGrowth_InvalidKindThrows()
    {
        Assert.Throws<ArgumentException>(() => _analytics.GetGrowth("gdp_usd", "USA", "adjacent", 10));
    }

    [Fact]
    public void Correlation_EmptyWhenNoSharedEntity()
    {
        Assert.Empty(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));
    }

    [Fact]
    public void Correlation_NullWhenOneEntity()
    {
        ResetObservations();
        InsertPair("USA", "gdp_usd", 10);
        InsertPair("USA", "population", 100);

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(1, result.N);
        Assert.Null(result.Correlation);
    }

    [Fact]
    public void Correlation_SameMetricOneEntity_IsUndefined()
    {
        ResetObservations();
        InsertPair("USA", "gdp_usd", 10);

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "gdp_usd", "2024-01-01"));

        Assert.Equal(1, result.N);
        Assert.Null(result.Correlation);
    }

    [Fact]
    public void Correlation_NullWhenTwoEntities()
    {
        ResetObservations();
        foreach (var (entity, x, y) in new[] { ("USA", 1.0, 10.0), ("DEU", 2.0, 20.0) })
        {
            InsertPair(entity, "gdp_usd", x);
            InsertPair(entity, "population", y);
        }

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(2, result.N);
        Assert.Null(result.Correlation);
    }

    [Fact]
    public void Correlation_ProportionalPoints_IsOne()
    {
        ResetObservations();
        foreach (var (entity, x) in new[] { ("USA", 1.0), ("DEU", 2.0), ("FRA", 3.0) })
        {
            InsertPair(entity, "gdp_usd", x);
            InsertPair(entity, "population", x * 10);
        }

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(3, result.N);
        Assert.Equal(1.0, result.Correlation!.Value, 6);
    }

    [Fact]
    public void Correlation_DescendingCollinear_IsMinusOne()
    {
        ResetObservations();
        foreach (var (entity, x, y) in new[] { ("USA", 1.0, 30.0), ("DEU", 2.0, 20.0), ("FRA", 3.0, 10.0) })
        {
            InsertPair(entity, "gdp_usd", x);
            InsertPair(entity, "population", y);
        }

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(3, result.N);
        Assert.Equal(-1.0, result.Correlation!.Value, 6);
    }

    [Fact]
    public void Correlation_FivePoints_UsesRealCoefficient()
    {
        ResetObservations();
        var entities = new[] { "USA", "DEU", "FRA", "JPN", "GBR" };
        var x = new[] { 1.0, 2.0, 3.0, 4.0, 5.0 };
        var y = new[] { 2.0, 1.0, 4.0, 3.0, 5.0 };
        for (var i = 0; i < entities.Length; i++)
        {
            InsertPair(entities[i], "gdp_usd", x[i]);
            InsertPair(entities[i], "population", y[i]);
        }

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(5, result.N);
        Assert.Equal(0.8, result.Correlation!.Value, 6);
    }

    [Fact]
    public void Correlation_NullWhenZeroVariance()
    {
        ResetObservations();
        foreach (var (entity, x) in new[] { ("USA", 1.0), ("DEU", 2.0), ("FRA", 3.0) })
        {
            InsertPair(entity, "gdp_usd", x);
            InsertPair(entity, "population", 10.0);
        }

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(3, result.N);
        Assert.Null(result.Correlation);
    }

    [Fact]
    public void Correlation_DeduplicatesByLatestEndDate()
    {
        ResetObservations();
        foreach (var (entity, x) in new[] { ("USA", 10.0), ("DEU", 20.0), ("FRA", 30.0) })
        {
            InsertPair(entity, "gdp_usd", x);
            InsertPair(entity, "population", x * 10);
        }

        // A stale duplicate for USA; the latest end_date (10) must win.
        InsertRaw("USA", "gdp_usd", "2024-01-01", "2024-06-30", 999);

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(3, result.N);
        Assert.Equal(1.0, result.Correlation!.Value, 6);
    }

    [Fact]
    public void Correlation_ExcludesAggregateEntities()
    {
        ResetObservations();
        foreach (var (entity, x) in new[] { ("USA", 1.0), ("DEU", 2.0), ("FRA", 3.0) })
        {
            InsertPair(entity, "gdp_usd", x);
            InsertPair(entity, "population", x * 10);
        }

        InsertPair("WLD", "gdp_usd", 1000);
        InsertPair("WLD", "population", 1);

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(3, result.N);
        Assert.Equal(1.0, result.Correlation!.Value, 6);
    }

    [Fact]
    public void Correlation_ExcludesInactiveAndPlaceholderEntities()
    {
        ResetObservations();
        foreach (var (entity, x) in new[] { ("USA", 1.0), ("DEU", 2.0), ("FRA", 3.0) })
        {
            InsertPair(entity, "gdp_usd", x);
            InsertPair(entity, "population", x * 10);
        }

        InsertPair("CHN", "gdp_usd", 1000);
        InsertPair("CHN", "population", 1);
        SetEntityActive("CHN", active: false);

        InsertPair("JPN", "gdp_usd", 1000);
        InsertPair("JPN", "population", 1);
        MakePlaceholder("JPN");

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "population", "2024-01-01"));

        Assert.Equal(3, result.N);
        Assert.Equal(1.0, result.Correlation!.Value, 6);
    }

    [Fact]
    public void Correlation_SameMetricThreeEntitiesWithVariance_IsOne()
    {
        ResetObservations();
        foreach (var (entity, x) in new[] { ("USA", 1.0), ("DEU", 2.0), ("FRA", 3.0) })
        {
            InsertPair(entity, "gdp_usd", x);
        }

        var result = Assert.Single(_analytics.GetCorrelation("gdp_usd", "gdp_usd", "2024-01-01"));

        Assert.Equal(3, result.N);
        Assert.Equal(1.0, result.Correlation!.Value, 6);
    }

    private void InsertObservation(string entityCode, string metricCode, int year, double value)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val)
            SELECT m.metric_id, e.entity_id, s.source_id, @start, @end, @value
            FROM dbe_metrics m, dbe_entities e, dbe_sources s
            WHERE m.metric_code = @metric AND e.entity_code = @entity AND s.metric_id = m.metric_id
            ON CONFLICT (metric_id, entity_id, start_date, end_date) DO UPDATE SET val = excluded.val;
            """;
        command.Parameters.AddWithValue("@start", $"{year}-01-01");
        command.Parameters.AddWithValue("@end", $"{year}-12-31");
        command.Parameters.AddWithValue("@value", value);
        command.Parameters.AddWithValue("@metric", metricCode);
        command.Parameters.AddWithValue("@entity", entityCode);
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Entities_FilterByCodeAndName()
    {
        var byCode = _analytics.GetEntities("CHN", null, 10);
        Assert.Single(byCode);
        Assert.Equal("CHN", byCode[0].EntityCode);

        var byName = _analytics.GetEntities("United States", null, 10);
        Assert.Single(byName);
        Assert.Equal("USA", byName[0].EntityCode);
    }

    [Fact]
    public void Growth_ReturnsYearOverYearGrowth()
    {
        var growth = _analytics.GetGrowth("gdp_usd", "USA", "yoy", 10);

        Assert.Equal(2, growth.Count);
        var latest = growth[^1];
        Assert.Equal("2024-01-01", latest.Period);
        Assert.Equal(300.0, latest.Value);
        // (300 - 200) / 200 * 100 = 50%
        Assert.Equal(50.0, latest.GrowthPct);
    }

    [Fact]
    public void Growth_ComparesSameQuarterOneYearEarlier_NotTheAdjacentQuarter()
    {
        ReplaceObservations(
            (new DateOnly(2023, 1, 1), new DateOnly(2023, 3, 31), 100),
            (new DateOnly(2023, 4, 1), new DateOnly(2023, 6, 30), 150),
            (new DateOnly(2024, 1, 1), new DateOnly(2024, 3, 31), 110));

        var growth = _analytics.GetGrowth("gdp_usd", "USA", "yoy", 10);

        var point = Assert.Single(growth);
        Assert.Equal("2024-01-01", point.Period);
        Assert.Equal(10.0, point.GrowthPct);
    }

    [Fact]
    public void Growth_OmitsUndefinedZeroBase_AndKeepsTheJsonFinite()
    {
        ReplaceObservations(
            (new DateOnly(2023, 1, 1), new DateOnly(2023, 12, 31), 0),
            (new DateOnly(2024, 1, 1), new DateOnly(2024, 12, 31), 100));

        Assert.Empty(_analytics.GetGrowth("gdp_usd", "USA", "yoy", 10));
        Assert.Empty(_analytics.GetGrowth("gdp_usd", "USA", "cagr", 10));
    }

    [Fact]
    public void Growth_HandlesSignChangeAndRejectsUnknownKind()
    {
        ReplaceObservations(
            (new DateOnly(2023, 1, 1), new DateOnly(2023, 12, 31), -100),
            (new DateOnly(2024, 1, 1), new DateOnly(2024, 12, 31), 100));

        var point = Assert.Single(_analytics.GetGrowth("gdp_usd", "USA", "yoy", 10));
        Assert.True(double.IsFinite(point.GrowthPct));
        Assert.Equal(200.0, point.GrowthPct);
        Assert.Throws<ArgumentException>(() => _analytics.GetGrowth("gdp_usd", "USA", "bogus", 10));
    }

    private void ReplaceObservations(params (DateOnly Start, DateOnly End, double Val)[] rows)
    {
        using var connection = _factory.Open();
        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM dbe_observations";
            delete.ExecuteNonQuery();
        }

        foreach (var (start, end, val) in rows)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText =
                "INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val) " +
                "SELECT m.metric_id, e.entity_id, s.source_id, @start, @end, @val " +
                "FROM dbe_metrics m, dbe_entities e, dbe_sources s " +
                "WHERE m.metric_code = 'gdp_usd' AND e.entity_code = 'USA' " +
                "AND s.provider = 'WB' AND s.dataset = 'WDI' AND s.indicator_code = 'NY.GDP.MKTP.CD'";
            insert.Parameters.AddWithValue("@start", start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("@end", end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("@val", val);
            insert.ExecuteNonQuery();
        }
    }

    [Fact]
    public void Ranking_ReturnsTopMetrics()
    {
        var ranking = _analytics.GetRanking("gdp_usd", "2024-01-01", "desc", 10);

        Assert.Single(ranking);
        Assert.Equal("USA", ranking[0].EntityCode);
        Assert.Equal("United States", ranking[0].EntityName);
        Assert.Equal(300.0, ranking[0].Value);
    }

    [Fact]
    public void Freshness_ReturnsObservationInfo()
    {
        var freshness = _analytics.GetFreshness();

        var gdp = freshness.FirstOrDefault(f => f.MetricCode == "gdp_usd");
        Assert.NotNull(gdp);
        Assert.Equal("2024-01-01", gdp.LatestPeriod);
        Assert.Equal(3, gdp.RowCount);
    }

    private void ResetObservations()
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM dbe_observations;";
        command.ExecuteNonQuery();
    }

    private void InsertPair(string entityCode, string metricCode, double value)
        => InsertRaw(entityCode, metricCode, "2024-01-01", "2024-12-31", value);

    private void InsertRaw(string entityCode, string metricCode, string start, string end, double value)
    {
        EnsureSource(metricCode);
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val)
            SELECT m.metric_id, e.entity_id, s.source_id, @start, @end, @value
            FROM dbe_metrics m, dbe_entities e, dbe_sources s
            WHERE m.metric_code = @metric AND e.entity_code = @entity
              AND s.metric_id = m.metric_id AND s.provider = 'TEST'
            ON CONFLICT (metric_id, entity_id, start_date, end_date) DO UPDATE SET val = excluded.val;
            """;
        command.Parameters.AddWithValue("@start", start);
        command.Parameters.AddWithValue("@end", end);
        command.Parameters.AddWithValue("@value", value);
        command.Parameters.AddWithValue("@metric", metricCode);
        command.Parameters.AddWithValue("@entity", entityCode);
        command.ExecuteNonQuery();
    }

    private void EnsureSource(string metricCode)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_sources (provider, dataset, indicator_code, metric_id, dimension_key, entity_scope)
            SELECT 'TEST', 'TEST', @metric, m.metric_id, '{}', 'test'
            FROM dbe_metrics m WHERE m.metric_code = @metric
            ON CONFLICT (provider, dataset, indicator_code) DO NOTHING;
            """;
        command.Parameters.AddWithValue("@metric", metricCode);
        command.ExecuteNonQuery();
    }

    private void SetEntityActive(string entityCode, bool active)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE dbe_entities SET is_active = @active WHERE entity_code = @entity;";
        command.Parameters.AddWithValue("@active", active ? 1 : 0);
        command.Parameters.AddWithValue("@entity", entityCode);
        command.ExecuteNonQuery();
    }

    private void MakePlaceholder(string entityCode)
    {
        using var connection = _factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE dbe_entities SET entity_name = entity_code WHERE entity_code = @entity;";
        command.Parameters.AddWithValue("@entity", entityCode);
        command.ExecuteNonQuery();
    }
}
