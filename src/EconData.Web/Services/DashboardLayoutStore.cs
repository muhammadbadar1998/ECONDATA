using System.Globalization;
using System.Text.Json;

namespace EconData.Web.Services;

public sealed class DashboardLayoutStore
{
    public const int CurrentVersion = 1;
    public const int MaxWidgets = 24;
    public const int GridColumns = 12;

    public static readonly IReadOnlySet<string> AllowedTypes =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "series", "coverage", "snapshot", "runs", "growth", "ranking", "correlation", "freshness",
        };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Action<string, string> _moveFile;

    public DashboardLayoutStore(string filePath, Action<string, string>? moveFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
        _moveFile = moveFile ?? ((source, destination) => File.Move(source, destination, overwrite: true));
    }

    public string FilePath { get; }

    public DashboardLayout Load() => LoadWithStatus().Layout;

    /// <summary>
    /// Loads the layout. A corrupt or unreadable file is quarantined to
    /// <c>.corrupt-&lt;utc&gt;.bak</c> and the default layout is returned with a warning;
    /// callers should suppress autosave until the warning is acknowledged.
    /// </summary>
    public DashboardLayoutLoadResult LoadWithStatus()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new DashboardLayoutLoadResult(DefaultLayout(), null, null);
            }

            var layout = JsonSerializer.Deserialize<DashboardLayout>(File.ReadAllText(FilePath), JsonOptions);
            var error = Validate(layout);
            return error is null
                ? new DashboardLayoutLoadResult(layout!, null, null)
                : Recover(error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Recover(ex.Message);
        }
    }

    private DashboardLayoutLoadResult Recover(string reason)
    {
        var backup = FilePath + ".corrupt-" +
            DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + ".bak";
        try
        {
            _moveFile(FilePath, backup);
            return new DashboardLayoutLoadResult(
                DefaultLayout(),
                $"The dashboard layout was invalid ({reason}). A backup was saved to {backup}; autosave is paused until you acknowledge.",
                backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DashboardLayoutLoadResult(
                DefaultLayout(),
                $"The dashboard layout was invalid ({reason}) and could not be backed up ({ex.Message}); autosave is paused until you acknowledge.",
                null);
        }
    }

    public async Task SaveAsync(DashboardLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var error = Validate(layout);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(layout));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var revision = ReadRevision() + 1;
            await WriteLockedAsync(layout, revision, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Saves only when the persisted revision still matches <paramref name="expectedRevision"/>.
    /// A stale revision returns a conflict and leaves the file unchanged.
    /// </summary>
    public async Task<DashboardSaveResult> TrySaveAsync(
        DashboardLayout layout,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var error = Validate(layout);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(layout));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = ReadRevision();
            if (current != expectedRevision)
            {
                return new DashboardSaveResult(false, current, "The layout was changed in another tab.");
            }

            var revision = current + 1;
            await WriteLockedAsync(layout, revision, cancellationToken).ConfigureAwait(false);
            return new DashboardSaveResult(true, revision, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private long ReadRevision()
    {
        if (!File.Exists(FilePath))
        {
            return 0;
        }

        var layout = JsonSerializer.Deserialize<DashboardLayout>(File.ReadAllText(FilePath), JsonOptions);
        return layout?.Revision ?? 0;
    }

    private async Task WriteLockedAsync(DashboardLayout layout, long revision, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = FilePath + ".tmp";
        var payload = layout with { Revision = revision };
        await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(payload, JsonOptions), cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, FilePath, overwrite: true);
    }

    public static string? Validate(DashboardLayout? layout)
    {
        if (layout is null)
        {
            return "Layout is required.";
        }

        if (layout.Version != CurrentVersion)
        {
            return $"Unsupported layout version: {layout.Version}.";
        }

        if (layout.Widgets is null)
        {
            return "Widgets are required.";
        }

        if (layout.Widgets.Count > MaxWidgets)
        {
            return $"At most {MaxWidgets} widgets are allowed.";
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var widget in layout.Widgets)
        {
            if (widget is null)
            {
                return "Widget entries cannot be null.";
            }

            if (string.IsNullOrWhiteSpace(widget.Id) || widget.Id.Length > 64)
            {
                return "Widget id must be between 1 and 64 characters.";
            }

            if (!ids.Add(widget.Id))
            {
                return $"Duplicate widget id: {widget.Id}.";
            }

            if (!AllowedTypes.Contains(widget.Type ?? string.Empty))
            {
                return $"Unknown widget type: {widget.Type}.";
            }

            if (widget.Title is null || widget.Title.Length > 120)
            {
                return "Widget title must be at most 120 characters.";
            }

            if (widget.X is < 0 or >= GridColumns || widget.Y is < 0 or > 1000)
            {
                return $"Widget '{widget.Id}' has an invalid position.";
            }

            if (widget.W is < 1 or > GridColumns || widget.H is < 1 or > GridColumns)
            {
                return $"Widget '{widget.Id}' has an invalid size.";
            }

            if (widget.Config is null)
            {
                return $"Widget '{widget.Id}' is missing its config.";
            }

            if (TooLong(widget.Config.Entity) || TooLong(widget.Config.Metric) || TooLong(widget.Config.Category)
                || TooLong(widget.Config.Kind) || TooLong(widget.Config.Period) || TooLong(widget.Config.Direction)
                || TooLong(widget.Config.MetricA) || TooLong(widget.Config.MetricB))
            {
                return $"Widget '{widget.Id}' has an invalid config value.";
            }

            if (widget.Type == "growth" && widget.Config.Periods is int periods && (periods < 1 || periods > 50))
            {
                return $"Widget '{widget.Id}' has an invalid periods value.";
            }

            var required = widget.Type switch
            {
                "series" => new[] { widget.Config.Entity, widget.Config.Metric },
                "snapshot" => new[] { widget.Config.Entity },
                "growth" => new[] { widget.Config.Entity, widget.Config.Metric },
                "ranking" => new[] { widget.Config.Metric, widget.Config.Period },
                "correlation" => new[] { widget.Config.MetricA, widget.Config.MetricB, widget.Config.Period },
                _ => Array.Empty<string?>(),
            };
            if (required.Any(string.IsNullOrWhiteSpace))
            {
                return $"Widget '{widget.Id}' is missing required config.";
            }

            if (widget.Type == "growth" && widget.Config.Kind is not ("yoy" or "cagr"))
            {
                return $"Widget '{widget.Id}' has an invalid growth kind.";
            }

            if (widget.Type == "ranking" && widget.Config.Direction is not ("asc" or "desc"))
            {
                return $"Widget '{widget.Id}' has an invalid ranking direction.";
            }
        }

        return null;
    }

    public static DashboardLayout DefaultLayout() => new(
        CurrentVersion,
        new[]
        {
            new DashboardWidget(
                "w_series", "series", "USA - GDP (current US$)", 0, 0, 6, 3,
                new DashboardWidgetConfig("USA", "gdp_usd", null, null, null, null, null, null)),
            new DashboardWidget(
                "w_coverage", "coverage", "Observations by metric", 6, 0, 6, 3,
                new DashboardWidgetConfig(null, null, null, null, null, null, null, null)),
            new DashboardWidget(
                "w_snapshot", "snapshot", "USA - latest values", 0, 3, 6, 3,
                new DashboardWidgetConfig("USA", null, null, null, null, null, null, null)),
            new DashboardWidget(
                "w_runs", "runs", "Execution seconds per run", 6, 3, 6, 3,
                new DashboardWidgetConfig(null, null, null, null, null, null, null, null)),
        });

    private static bool TooLong(string? value) => value is { Length: > 64 };
}
