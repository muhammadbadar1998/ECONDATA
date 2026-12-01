using EconData.Web.Services;

namespace EconData.Web.Tests;

public class DashboardLayoutStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _layoutPath;
    private readonly DashboardLayoutStore _store;

    public DashboardLayoutStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "econdata-layout-" + Guid.NewGuid().ToString("N"));
        _layoutPath = Path.Combine(_directory, "dashboards.json");
        _store = new DashboardLayoutStore(_layoutPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var layout = _store.Load();

        Assert.Equal(DashboardLayoutStore.CurrentVersion, layout.Version);
        Assert.Equal(4, layout.Widgets.Count);
        Assert.Contains(layout.Widgets, widget => widget.Type == "series");
        Assert.Contains(layout.Widgets, widget => widget.Type == "coverage");
        Assert.Contains(layout.Widgets, widget => widget.Type == "snapshot");
        Assert.Contains(layout.Widgets, widget => widget.Type == "runs");
    }

    [Fact]
    public async Task Save_ThenLoad_RoundTrips()
    {
        var original = DashboardLayoutStore.DefaultLayout();
        var first = original.Widgets[0] with { X = 6, Y = 0, Title = "Moved widget" };
        var layout = original with { Widgets = new[] { first }.Concat(original.Widgets.Skip(1)).ToList() };

        await _store.SaveAsync(layout);

        Assert.True(File.Exists(_layoutPath));
        var loaded = _store.Load();
        Assert.Equal("Moved widget", loaded.Widgets[0].Title);
        Assert.Equal(6, loaded.Widgets[0].X);
        Assert.Equal(layout.Widgets.Count, loaded.Widgets.Count);
    }

    [Fact]
    public void Load_CorruptLayout_QuarantinesAndWarns()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_layoutPath, "{ not-json");

        var result = _store.LoadWithStatus();

        Assert.Equal(DashboardLayoutStore.DefaultLayout().Widgets.Count, result.Layout.Widgets.Count);
        Assert.NotNull(result.Warning);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.False(File.Exists(_layoutPath));
    }

    [Fact]
    public void Load_CorruptLayout_WhenBackupMoveFails_WarnsWithoutBackupPath()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_layoutPath, "{ not-json");
        var store = new DashboardLayoutStore(_layoutPath, (_, _) => throw new IOException("locked"));

        var result = store.LoadWithStatus();

        Assert.Equal(DashboardLayoutStore.DefaultLayout().Widgets.Count, result.Layout.Widgets.Count);
        Assert.Null(result.BackupPath);
        Assert.Contains("could not be backed up", result.Warning, StringComparison.Ordinal);
        Assert.True(File.Exists(_layoutPath));
    }

    [Fact]
    public async Task TrySave_InvalidLayout_Throws()
    {
        var invalid = new DashboardLayout(
            DashboardLayoutStore.CurrentVersion,
            new[]
            {
                new DashboardWidget("", "series", "bad", 0, 0, 1, 1, new DashboardWidgetConfig(null, null, null, null, null, null, null, null)),
            });

        await Assert.ThrowsAsync<ArgumentException>(() => _store.TrySaveAsync(invalid, expectedRevision: 0));
    }

    [Fact]
    public async Task TrySave_StaleRevision_ConflictsAndLeavesFileUnchanged()
    {
        var defaults = DashboardLayoutStore.DefaultLayout();
        var first = new DashboardLayout(
            DashboardLayoutStore.CurrentVersion,
            new[] { defaults.Widgets[0] with { Title = "first tab" } });
        var second = new DashboardLayout(
            DashboardLayoutStore.CurrentVersion,
            new[] { defaults.Widgets[0] with { Title = "stale tab" } });

        var saved = await _store.TrySaveAsync(first, expectedRevision: 0);
        var conflict = await _store.TrySaveAsync(second, expectedRevision: 0);

        Assert.True(saved.Saved);
        Assert.Equal(1, saved.Revision);
        Assert.False(conflict.Saved);
        Assert.Equal(1, conflict.Revision);
        Assert.NotNull(conflict.Error);
        var loaded = _store.Load();
        Assert.Equal("first tab", loaded.Widgets.Single().Title);
        Assert.Equal(1, loaded.Revision);
    }

    [Fact]
    public async Task Save_EmptyLayout_RoundTrips()
    {
        var empty = new DashboardLayout(DashboardLayoutStore.CurrentVersion, Array.Empty<DashboardWidget>());

        await _store.SaveAsync(empty);

        Assert.Empty(_store.Load().Widgets);
    }

    [Fact]
    public void Load_CorruptOrWrongVersion_ReturnsDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_layoutPath, "{ not-json");
        Assert.Equal(4, _store.Load().Widgets.Count);

        File.WriteAllText(_layoutPath, """{"version":99,"widgets":[]}""");
        Assert.Equal(4, _store.Load().Widgets.Count);
    }

    [Fact]
    public void Validate_RejectsInvalidLayouts()
    {
        var defaults = DashboardLayoutStore.DefaultLayout();

        Assert.NotNull(DashboardLayoutStore.Validate(null));
        Assert.NotNull(DashboardLayoutStore.Validate(defaults with { Version = 2 }));

        var duplicate = defaults with
        {
            Widgets = new[] { defaults.Widgets[0], defaults.Widgets[0] }
        };
        Assert.NotNull(DashboardLayoutStore.Validate(duplicate));

        var badSize = defaults with
        {
            Widgets = new[] { defaults.Widgets[0] with { W = 0 } }
        };
        Assert.NotNull(DashboardLayoutStore.Validate(badSize));

        var badType = defaults with
        {
            Widgets = new[] { defaults.Widgets[0] with { Type = "pie" } }
        };
        Assert.NotNull(DashboardLayoutStore.Validate(badType));

        var tooMany = defaults with
        {
            Widgets = Enumerable.Range(0, DashboardLayoutStore.MaxWidgets + 1)
                .Select(index => defaults.Widgets[0] with { Id = $"w_{index}" })
                .ToList()
        };
        Assert.NotNull(DashboardLayoutStore.Validate(tooMany));

        Assert.Null(DashboardLayoutStore.Validate(defaults));
    }

    [Fact]
    public void Validate_RejectsMalformedWidgets()
    {
        var series = DashboardLayoutStore.DefaultLayout().Widgets[0];

        Assert.NotNull(DashboardLayoutStore.Validate(defaults(null!)));
        Assert.Null(DashboardLayoutStore.Validate(new DashboardLayout(DashboardLayoutStore.CurrentVersion, Array.Empty<DashboardWidget>())));
        Assert.NotNull(DashboardLayoutStore.Validate(one(null!)));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Id = "   " })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Id = new string('x', 65) })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Type = null! })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Title = null! })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Title = new string('x', 121) })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { X = -1 })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { X = DashboardLayoutStore.GridColumns })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Y = -1 })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Y = 1001 })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { H = 0 })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { W = DashboardLayoutStore.GridColumns + 1 })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with { Config = null! })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(series with
        {
            Config = series.Config with { Entity = new string('x', 65) },
        })));

        var growth = series with { Type = "growth", Config = series.Config with { Periods = 0, Kind = "yoy" } };
        Assert.NotNull(DashboardLayoutStore.Validate(one(growth)));
        Assert.NotNull(DashboardLayoutStore.Validate(one(growth with { Config = growth.Config with { Periods = 51 } })));
        Assert.NotNull(DashboardLayoutStore.Validate(one(growth with { Config = growth.Config with { Periods = 10, Kind = "raw" } })));

        var ranking = series with
        {
            Type = "ranking",
            Config = series.Config with { Metric = "gdp_usd", Period = "2024-01-01", Direction = "sideways" },
        };
        Assert.NotNull(DashboardLayoutStore.Validate(one(ranking)));

        var missingMetric = series with { Config = series.Config with { Metric = null } };
        Assert.NotNull(DashboardLayoutStore.Validate(one(missingMetric)));

        var snapshot = series with { Type = "snapshot", Config = series.Config with { Entity = null } };
        Assert.NotNull(DashboardLayoutStore.Validate(one(snapshot)));

        var growthMissingMetric = growth with { Config = growth.Config with { Metric = null, Periods = 10 } };
        Assert.NotNull(DashboardLayoutStore.Validate(one(growthMissingMetric)));

        var rankingMissingPeriod = ranking with { Config = ranking.Config with { Period = null, Direction = "asc" } };
        Assert.NotNull(DashboardLayoutStore.Validate(one(rankingMissingPeriod)));

        var correlationMissingMetric = series with
        {
            Type = "correlation",
            Config = series.Config with { MetricA = "gdp_usd", MetricB = null, Period = "2024-01-01" },
        };
        Assert.NotNull(DashboardLayoutStore.Validate(one(correlationMissingMetric)));

        var validRanking = ranking with { Config = ranking.Config with { Direction = "asc" } };
        Assert.Null(DashboardLayoutStore.Validate(one(validRanking)));
    }

    [Fact]
    public async Task Save_InvalidLayout_ThrowsWithoutWriting()
    {
        var invalid = DashboardLayoutStore.DefaultLayout() with { Version = 2 };

        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveAsync(invalid));

        Assert.False(File.Exists(_layoutPath));
    }

    [Fact]
    public void Load_FileIsDirectory_ReturnsDefaults()
    {
        Directory.CreateDirectory(_layoutPath);

        Assert.Equal(4, _store.Load().Widgets.Count);
    }

    [Fact]
    public void Load_InvalidWidget_ReturnsDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _layoutPath,
            """{"version":1,"widgets":[{"id":"w","type":"nope","title":"bad","x":0,"y":0,"w":1,"h":1,"config":{}}]}""");

        Assert.Equal(4, _store.Load().Widgets.Count);
    }

    private static DashboardLayout defaults(IReadOnlyList<DashboardWidget> widgets)
        => new(DashboardLayoutStore.CurrentVersion, widgets);

    private static DashboardLayout one(DashboardWidget widget)
        => defaults(new[] { widget });
}
