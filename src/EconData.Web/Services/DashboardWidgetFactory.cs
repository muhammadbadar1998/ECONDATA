using EconData.Core.Analytics;

namespace EconData.Web.Services;

/// <summary>The add-widget palette state, kept free of Blazor types so it is testable.</summary>
public sealed record WidgetDraft(
    string Type,
    string? Entity = null,
    string? Metric = null,
    string? Kind = null,
    int Periods = 10,
    string? Period = null,
    string? Direction = null,
    string? MetricA = null,
    string? MetricB = null);

/// <summary>
/// Maps a <see cref="WidgetDraft"/> to the exact <see cref="DashboardWidgetConfig"/>
/// fields each chart reads. Positional construction is deliberately avoided: growth
/// previously stored its kind in Period and its period in Direction.
/// </summary>
public static class DashboardWidgetFactory
{
    public static DashboardWidget Create(WidgetDraft draft, int y, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!DashboardLayoutStore.AllowedTypes.Contains(draft.Type))
        {
            throw new ArgumentException($"Unknown widget type: {draft.Type}.", nameof(draft));
        }

        var type = draft.Type;
        var entity = type is "series" or "snapshot" or "growth" ? draft.Entity : null;
        var metric = type is "series" or "growth" or "ranking" ? draft.Metric : null;
        var config = new DashboardWidgetConfig(
            Entity: entity,
            Metric: metric,
            Category: null,
            Kind: type == "growth" ? (string.IsNullOrWhiteSpace(draft.Kind) ? "yoy" : draft.Kind) : null,
            Period: type is "ranking" or "correlation" ? draft.Period : null,
            Direction: type == "ranking" ? (string.IsNullOrWhiteSpace(draft.Direction) ? "desc" : draft.Direction) : null,
            MetricA: type == "correlation" ? draft.MetricA : null,
            MetricB: type == "correlation" ? draft.MetricB : null,
            Periods: type == "growth" ? Math.Clamp(draft.Periods, 1, AnalyticsLimits.MaxPeriods) : null);

        var title = type switch
        {
            "series" => $"{entity} - {metric}",
            "snapshot" => $"{entity} - latest values",
            "coverage" => "Observations by metric",
            "runs" => "Pipeline run duration (seconds)",
            "growth" => $"{entity} - {metric} {config.Kind} growth",
            "ranking" => $"Top {metric}",
            "correlation" => $"{config.MetricA} vs {config.MetricB}",
            // Validation above guarantees the remaining allowed type is freshness.
            _ => "Metric freshness",
        };

        return new DashboardWidget(
            id ?? "w_" + Guid.NewGuid().ToString("N")[..8],
            type,
            title,
            0,
            y,
            6,
            3,
            config);
    }

    /// <summary>
    /// Applies the edit form to an existing widget. Fields the editor does not show are
    /// preserved: editing a growth widget must not erase its entity or metric.
    /// </summary>
    public static DashboardWidget ApplyEdit(DashboardWidget widget, string? title, string? entity, string? metric)
    {
        ArgumentNullException.ThrowIfNull(widget);
        var config = widget.Config with
        {
            Entity = widget.Type is "series" or "snapshot" ? entity : widget.Config.Entity,
            Metric = widget.Type == "series" ? metric : widget.Config.Metric,
        };

        return widget with
        {
            Title = string.IsNullOrWhiteSpace(title) ? widget.Title : title.Trim(),
            Config = config,
        };
    }
}
