using System.Reflection;
using AdminKit.Data;
using AdminKit.Modules;
using Microsoft.AspNetCore.Components;

namespace AdminKit;

/// <summary>A widget with the host settings applied.</summary>
/// <param name="Entry">The widget.</param>
/// <param name="Width">The width in the grid.</param>
/// <param name="Parameters">The component parameters from the host, or null.</param>
internal sealed record AdminDashboardItem(AdminWidgetEntry Entry, AdminWidgetWidth Width, IReadOnlyDictionary<string, object?> Parameters);

/// <summary>Applies the host settings to the widgets of the catalog and checks the settings on start.</summary>
internal static class AdminDashboardLayout
{
    /// <summary>The widgets that the host did not disable, in the order of the host settings, then of the module.</summary>
    public static List<AdminDashboardItem> Arrange(IEnumerable<AdminWidgetEntry> widgets, AdminDashboardOptions options)
    {
        ArgumentNullException.ThrowIfNull(widgets);
        ArgumentNullException.ThrowIfNull(options);
        var empty = new Dictionary<string, object?>();
        var items = new List<(AdminDashboardItem Item, int Order)>();
        foreach (var widget in widgets)
        {
            options.Widgets.TryGetValue(widget.Id, out var settings);
            if (settings is { Enabled: false })
            {
                continue;
            }

            var parameters = settings is { Parameters.Count: > 0 }
                ? new Dictionary<string, object?>(settings.Parameters, StringComparer.OrdinalIgnoreCase)
                : empty;
            items.Add((new AdminDashboardItem(widget, settings?.Width ?? widget.Widget.Width, parameters), settings?.Order ?? widget.Widget.Order));
        }

        // A stable sort: the catalog order (order, title, module) stays for equal values.
        return [.. items.OrderBy(i => i.Order).Select(i => i.Item)];
    }

    /// <summary>
    /// Applies the admin layer to the widgets that the host left enabled and the admin may see (ADR-0017):
    /// rows of other widgets are ignored; widgets with a position come first, sorted by it; the others
    /// keep the host order after them. Every widget is in the result; <c>Hidden</c> is the admin choice.
    /// </summary>
    public static List<(AdminDashboardItem Item, bool Hidden)> Order(IReadOnlyList<AdminDashboardItem> visible, IReadOnlyList<AdminDashboardPreference> rows)
    {
        ArgumentNullException.ThrowIfNull(visible);
        ArgumentNullException.ThrowIfNull(rows);
        var byId = rows.ToDictionary(r => r.WidgetId, StringComparer.Ordinal);
        return [.. visible
            .Select(item => (Item: item, Row: byId.GetValueOrDefault(item.Entry.Id)))
            .OrderBy(x => x.Row?.Position is null ? 1 : 0)
            .ThenBy(x => x.Row?.Position ?? 0)
            .Select(x => (x.Item, x.Row?.Hidden ?? false))];
    }

    /// <summary>The widgets that the admin did not hide, in the order of <see cref="Order"/>.</summary>
    public static List<AdminDashboardItem> Merge(IReadOnlyList<AdminDashboardItem> visible, IReadOnlyList<AdminDashboardPreference> rows) =>
        [.. Order(visible, rows).Where(x => !x.Hidden).Select(x => x.Item)];

    /// <summary>The problems of the dashboard options: they stop the start.</summary>
    public static IEnumerable<string> Validate(AdminDashboardOptions options, AdminModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(catalog);

        if (AdminDashboardTimeZone.TryFind(options.TimeZone) is null)
        {
            yield return $"AdminKit options: Dashboard.TimeZone '{options.TimeZone}' is not a time zone of this system. Use an IANA ID such as 'UTC' or 'Europe/Kyiv'.";
        }

        if (options.CacheDuration < AdminDashboardOptions.MinCacheDuration || options.CacheDuration > AdminDashboardOptions.MaxCacheDuration)
        {
            yield return $"AdminKit options: Dashboard.CacheDuration {options.CacheDuration} is outside 1 to 5 minutes.";
        }

        // A widget that failed the catalog checks has a catalog error already; it is not a known ID here.
        var known = catalog.Widgets.ToDictionary(w => w.Id, StringComparer.Ordinal);
        foreach (var (id, settings) in options.Widgets)
        {
            if (!known.TryGetValue(id, out var widget))
            {
                yield return $"AdminKit options: Dashboard.Widget('{id}') names no widget. Known widget IDs: {(known.Count == 0 ? "none" : string.Join(", ", known.Keys.Order(StringComparer.Ordinal)))}.";
                continue;
            }

            if (settings.Width is { } width && !Enum.IsDefined(width))
            {
                yield return $"AdminKit options: Dashboard.Widget('{id}') has the width {(int)width}, which is not valid. Use AdminWidgetWidth.Third, TwoThirds or Full.";
            }

            foreach (var name in settings.Parameters.Keys)
            {
                if (!IsParameter(widget.Widget.Component, name))
                {
                    yield return $"AdminKit options: Dashboard.Widget('{id}') sets the parameter '{name}', but {widget.Widget.Component.FullName} has no public [Parameter] property with that name.";
                }
            }
        }
    }

    private static bool IsParameter(Type component, string name) => component
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Any(p => p.IsDefined(typeof(ParameterAttribute), inherit: true) && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}
