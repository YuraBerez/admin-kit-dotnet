namespace AdminKit;

/// <summary>
/// Hides a dashboard widget when the host cannot supply its data, for example when a service that the
/// widget needs is not registered. A module registers an implementation as a singleton
/// (<c>builder.Services.AddSingleton&lt;IAdminWidgetAvailability, ...&gt;()</c>). The dashboard asks it
/// each time it builds the list of widgets, after the permission check. A check that throws hides the widget and is logged.
/// A widget with no implementation is always available.
/// </summary>
public interface IAdminWidgetAvailability
{
    /// <summary>The ID of the widget (<c>&lt;module id&gt;.&lt;key&gt;</c>).</summary>
    string WidgetId { get; }

    /// <summary>True when the widget can show data. It must be fast and must not read a database.</summary>
    /// <param name="services">A scope that the dashboard creates once for each load and shares between all checks.</param>
    /// <returns>False to hide the widget.</returns>
    bool IsAvailable(IServiceProvider services);
}
