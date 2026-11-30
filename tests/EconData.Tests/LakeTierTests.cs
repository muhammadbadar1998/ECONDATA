using System.Collections;
using EconData.Core.Analytics;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using Microsoft.Data.Sqlite;
using NLog;
using Parquet;

namespace EconData.Tests;

public class LakeTierTests : IDisposable
{

    private readonly string _dir;
    private readonly LakePaths _paths;
    private readonly ILogger _logger = LogManager.CreateNullLogger();
    private readonly MetricsCatalog _catalog;

    public LakeTierTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-lake-" + Guid.NewGuid().ToString("N"));
        _paths = new LakePaths(_dir);
        _paths.EnsureDirectories();
        _catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Bronze_RoundTripsEveryRawSeriesFieldIncludingNulls()
    {
        var bronze = new BronzeTier(_paths, _logger);
        var series = new[]
        {
            new RawSeries(
                new Dictionary<string, string> { ["country"] = "USA", ["weo-subject"] = "NGDP" },
                new[] { "2022", "2023", null },
                new[] { "100", null, "not-a-number" },
                "United States"),
        };

        var path = await bronze.AppendAsync("gdp_usd", series, _catalog, "run1");

        Assert.True(File.Exists(path));
        Assert.Contains("gdp_usd", bronze.BronzeMetrics());
        Assert.NotEmpty(bronze.BronzeFiles("gdp_usd"));
        var back = await bronze.ReadAsync("gdp_usd");
        var item = Assert.Single(back);
        Assert.Equal(series[0].Dimensions, item.Dimensions);
        Assert.Equal(series[0].SeriesName, item.SeriesName);
        Assert.Equal(series[0].Periods, item.Periods);
        Assert.Equal(series[0].Values, item.Values);
        Assert.Null(item.Periods[2]);
        Assert.Null(item.Values[1]);
    }

    [Fact]
    public async Task Bronze_SecondRunAppendsWithoutRewritingFirst()
    {
        var bronze = new BronzeTier(_paths, _logger);
        var first = new[] { RawSeries("USA", new[] { "2020" }, new[] { "10" }) };
        var second = new[] { RawSeries("USA", new[] { "2020", "2021" }, new[] { "10", "20" }) };

        var path1 = await bronze.AppendAsync("gdp_usd", first, _catalog, "run1");
        var bytes1 = await File.ReadAllBytesAsync(path1);
        var path2 = await bronze.AppendAsync("gdp_usd", second, _catalog, "run2");

        Assert.NotEqual(path1, path2);
        Assert.Equal(bytes1, await File.ReadAllBytesAsync(path1));
        Assert.Equal(2, bronze.BronzeFiles("gdp_usd").Count);

        var all = await bronze.ReadAsync("gdp_usd");
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task Silver_InjectedWriteFailureLeavesPriorPartitionReadable()
    {
        var silver = new SilverTier(_paths, _logger);
        await silver.WriteAsync("gdp_usd", new[] { Obs("USA", 2020, 10) });
        var parquet = _paths.SilverFile("gdp_usd");
        var prior = await File.ReadAllBytesAsync(parquet);

        var failing = new ThrowingObservations(new[] { Obs("USA", 2020, 99), Obs("USA", 2021, 98) }, throwOnEnumeration: 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => silver.WriteAsync("gdp_usd", failing));

        Assert.Equal(prior, await File.ReadAllBytesAsync(parquet));
        var back = await silver.ReadAsync("gdp_usd");
        var row = Assert.Single(back);
        Assert.Equal(10, row.Val);
        Assert.Empty(Directory.GetFiles(_paths.SilverDir, "*.tmp-*"));
    }

    [Fact]
    public async Task Silver_CorruptPartitionIsSkippedAndStatusStaysSuccessful()
    {
        var silver = new SilverTier(_paths, _logger);
        await silver.WriteAsync("gdp_usd", new[] { Obs("USA", 2020, 10) });
        var corrupt = _paths.SilverFile("gdp_growth");
        Directory.CreateDirectory(Path.GetDirectoryName(corrupt)!);
        await File.WriteAllTextAsync(corrupt, "not parquet");

        var counts = await silver.RowCountsAsync();

        Assert.Equal(1, counts["gdp_usd"]);
        Assert.False(counts.ContainsKey("gdp_growth"));

        var service = new LakeStatusService(_paths, _logger);
        var status = await service.GetAsync();
        Assert.Equal(1, status.Silver.Rows);
        Assert.True(status.Silver.Present);
    }

    [Fact]
    public async Task Bronze_InjectedWriteFailureLeavesPriorRunReadable()
    {
        var bronze = new BronzeTier(_paths, _logger);
        var path = await bronze.AppendAsync("gdp_usd", new[] { RawSeries("USA", new[] { "2020" }, new[] { "10" }) }, _catalog, "run1");
        var prior = await File.ReadAllBytesAsync(path);

        var failing = new ThrowingRawSeries(new[] { RawSeries("FRA", new[] { "2021" }, new[] { "20" }) }, throwOnEnumeration: 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => bronze.AppendAsync("gdp_usd", failing, _catalog, "run1"));

        Assert.Equal(prior, await File.ReadAllBytesAsync(path));
        Assert.Single(await bronze.ReadAsync("gdp_usd"));
        Assert.Empty(Directory.GetFiles(_paths.BronzeDir, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Bronze_CorruptPartitionIsSkippedAndStatusStaysSuccessful()
    {
        var bronze = new BronzeTier(_paths, _logger);
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("USA", new[] { "2020" }, new[] { "10" }) }, _catalog, "run1");
        var corrupt = _paths.BronzeFile("UNKNOWN", "UNKNOWN", "gdp_growth", "run1");
        Directory.CreateDirectory(Path.GetDirectoryName(corrupt)!);
        await File.WriteAllTextAsync(corrupt, "not parquet");

        var counts = await bronze.RowCountsAsync();

        Assert.Equal(1, counts["gdp_usd"]);
        Assert.Equal(0, counts["gdp_growth"]);

        var service = new LakeStatusService(_paths, _logger);
        var status = await service.GetAsync();
        Assert.Equal(1, status.Bronze.Rows);
        Assert.True(status.Bronze.Present);
    }

    [Fact]
    public async Task Bronze_RowCountSumsRowGroupsAcrossFiles()
    {
        var bronze = new BronzeTier(_paths, _logger);
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("USA", new[] { "2020" }, new[] { "10" }) }, _catalog, "run1");
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("FRA", new[] { "2020" }, new[] { "20" }) }, _catalog, "run2");
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("DEU", new[] { "2020" }, new[] { "30" }) }, _catalog, "run3");

        var counts = await bronze.RowCountsAsync();
        Assert.Equal(3, counts["gdp_usd"]);

        var total = await bronze.RowCountAsync("gdp_usd");
        Assert.Equal(3, total);
    }

    [Fact]
    public async Task LakeStatus_ReportsNonZeroBronzeRows()
    {
        var service = new LakeStatusService(_paths, _logger);
        var bronze = new BronzeTier(_paths, _logger);
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("USA", new[] { "2020" }, new[] { "10" }) }, _catalog, "run1");
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("FRA", new[] { "2020" }, new[] { "20" }) }, _catalog, "run2");
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("DEU", new[] { "2020" }, new[] { "30" }) }, _catalog, "run3");

        var status = await service.GetAsync();
        Assert.Equal(3, status.Bronze.Rows);
        Assert.True(status.Bronze.Present);
    }

    [Fact]
    public async Task Silver_OverwritesPartition()
    {
        var silver = new SilverTier(_paths, _logger);
        await silver.WriteAsync("gdp_usd", new[] { Obs("USA", 2020, 10) });
        Assert.Single(silver.Partitions());

        await silver.WriteAsync("gdp_usd", new[] { Obs("USA", 2020, 10), Obs("USA", 2021, 20) });

        var counts = await silver.RowCountsAsync();
        Assert.Equal(2, counts["gdp_usd"]);
        Assert.Single(silver.Partitions());
    }

    [Fact]
    public async Task Silver_IsKeyStableAcrossRuns()
    {
        var silver = new SilverTier(_paths, _logger);
        var rows = new[] { Obs("USA", 2020, 10), Obs("FRA", 2020, 30) };

        await silver.WriteAsync("gdp_usd", rows);
        var first = await File.ReadAllBytesAsync(_paths.SilverFile("gdp_usd"));
        await silver.WriteAsync("gdp_usd", rows);

        var second = await File.ReadAllBytesAsync(_paths.SilverFile("gdp_usd"));
        Assert.Equal(first.Length, second.Length);
        var counts = await silver.RowCountsAsync();
        Assert.Equal(2, counts["gdp_usd"]);
    }

    [Fact]
    public async Task Silver_CountSidecarUsedAndSurvivesDeletion()
    {
        var silver = new SilverTier(_paths, _logger);
        await silver.WriteAsync("gdp_usd", new[] { Obs("USA", 2020, 10), Obs("USA", 2021, 20) });

        var parquet = _paths.SilverFile("gdp_usd");
        var sidecar = Path.ChangeExtension(parquet, ".count");
        Assert.True(File.Exists(sidecar));

        var counts = await silver.RowCountsAsync();
        Assert.Equal(2, counts["gdp_usd"]);

        // sidecar is fresh (written after parquet) so the second call skips the scan
        Assert.True(File.GetLastWriteTimeUtc(sidecar) >= File.GetLastWriteTimeUtc(parquet));
        counts = await silver.RowCountsAsync();
        Assert.Equal(2, counts["gdp_usd"]);

        // missing sidecar → falls back to a Parquet scan, still correct
        File.Delete(sidecar);
        counts = await silver.RowCountsAsync();
        Assert.Equal(2, counts["gdp_usd"]);
    }

    [Fact]
    public async Task Silver_EmptyAndMissingPartitionsAreSafe()
    {
        var silver = new SilverTier(_paths, _logger);

        Assert.Empty(await silver.ReadAsync("gdp_usd"));
        Assert.Empty(silver.Partitions());

        var missingSilver = new SilverTier(new LakePaths(Path.Combine(_paths.LakeDir, "absent")), _logger);
        Assert.Empty(missingSilver.Partitions());
        Assert.Empty(await missingSilver.ReadAsync("gdp_usd"));
        Assert.Empty(new BronzeTier(_paths, _logger).BronzeFiles("gdp_usd"));
        Assert.Empty(new BronzeTier(_paths, _logger).BronzeMetrics());
    }

    [Fact]
    public async Task Silver_RowCountsUsesSidecarAndFallsBackToScan()
    {
        var silver = new SilverTier(_paths, _logger);
        await silver.WriteAsync("gdp_usd", new[] { Obs("USA", 2020, 10), Obs("DEU", 2020, 20) });
        await silver.WriteAsync("gdp_growth", new[] { Obs("USA", 2020, 1) });
        Assert.Equal(new[] { "gdp_growth", "gdp_usd" }, silver.Partitions());

        var sidecar = Path.ChangeExtension(_paths.SilverFile("gdp_usd"), ".count");
        Assert.True(File.Exists(sidecar));
        Assert.Equal(2, (await silver.RowCountsAsync())["gdp_usd"]);

        File.WriteAllText(sidecar, "not json");
        File.SetLastWriteTimeUtc(sidecar, DateTime.UtcNow.AddHours(1));
        Assert.Equal(2, (await silver.RowCountsAsync())["gdp_usd"]);

        File.WriteAllText(sidecar, "{}");
        File.SetLastWriteTimeUtc(sidecar, DateTime.UtcNow.AddHours(1));
        Assert.Equal(2, (await silver.RowCountsAsync())["gdp_usd"]);

        File.SetLastWriteTimeUtc(sidecar, DateTime.UtcNow.AddDays(-1));
        Assert.Equal(2, (await silver.RowCountsAsync())["gdp_usd"]);
    }

    [Fact]
    public async Task BronzeAndSilverParquetHaveTheDocumentedColumns()
    {
        var bronze = new BronzeTier(_paths, _logger);
        await bronze.AppendAsync("gdp_usd", new[] { RawSeries("USA", new[] { "2020" }, new[] { "10" }) }, _catalog, "run1");

        var bronzeFile = Assert.Single(bronze.BronzeFiles("gdp_usd"));
        Assert.Equal(
            new[]
            {
                "metric_code", "provider", "dataset", "indicator_code", "series_name",
                "dimensions_json", "periods_json", "values_json", "run_id", "fetched_at",
            },
            await ColumnNames(bronzeFile));

        var silver = new SilverTier(_paths, _logger);
        await silver.WriteAsync("gdp_usd", new[] { Obs("USA", 2020, 10) });

        Assert.Equal(
            new[]
            {
                "metric_code", "entity_code", "entity_name", "start_date", "end_date",
                "val", "raw_val", "unit", "period_str", "extracted_at",
            },
            await ColumnNames(_paths.SilverFile("gdp_usd")));
    }

    private static async Task<IReadOnlyList<string>> ColumnNames(string path)
    {
        await using var stream = File.OpenRead(path);
        await using var reader = await ParquetReader.CreateAsync(stream);
        return reader.Schema.Fields.Select(field => field.Name).ToList();
    }

    private static RawSeries RawSeries(string country, string?[] periods, string?[] values)
        => new(new Dictionary<string, string> { ["country"] = country }, periods, values, country);

    private static ObservationRecord Obs(string entity, int year, double val)
        => new(
            entity,
            entity,
            new DateOnly(year, 1, 1),
            new DateOnly(year, 12, 31),
            val,
            val,
            "USD",
            year.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.UtcNow);

    private sealed class ThrowingObservations : IReadOnlyList<ObservationRecord>
    {
        private readonly IReadOnlyList<ObservationRecord> _items;
        private readonly int _throwOnEnumeration;
        private int _enumerations;

        public ThrowingObservations(IReadOnlyList<ObservationRecord> items, int throwOnEnumeration)
        {
            _items = items;
            _throwOnEnumeration = throwOnEnumeration;
        }

        public ObservationRecord this[int index] => _items[index];

        public int Count => _items.Count;

        public IEnumerator<ObservationRecord> GetEnumerator()
        {
            if (++_enumerations == _throwOnEnumeration)
            {
                throw new InvalidOperationException("injected observation write failure");
            }

            return _items.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ThrowingRawSeries : IReadOnlyList<RawSeries>
    {
        private readonly IReadOnlyList<RawSeries> _items;
        private readonly int _throwOnEnumeration;
        private int _enumerations;

        public ThrowingRawSeries(IReadOnlyList<RawSeries> items, int throwOnEnumeration)
        {
            _items = items;
            _throwOnEnumeration = throwOnEnumeration;
        }

        public RawSeries this[int index] => _items[index];

        public int Count => _items.Count;

        public IEnumerator<RawSeries> GetEnumerator()
        {
            if (++_enumerations == _throwOnEnumeration)
            {
                throw new InvalidOperationException("injected raw-series write failure");
            }

            return _items.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
