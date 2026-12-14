namespace AdminKit;

/// <summary>
/// Hides a dashboard widget when the host cannot supply its data, for example when a service that the
/// widget needs is not registered. A module registers an implementation as a singleton
/// (<c>builder.Services.AddSingleton&lt;IAdminWidgetAvailability, ...&gt;()</c>). The dashboard asks it
/// each time it builds the list of widgets, after the permission check. The checks of one load run one after the
/// other. A check that throws hides the widget and is logged. A check that takes longer than 2 seconds is
/// canceled (its token is canceled and the dashboard stops waiting for it), the widget is hidden and the dashboard
/// logs it.
/// A widget with no implementation is always available.
/// </summary>
public interface IAdminWidgetAvailability
{
    /// <summary>The ID of the widget (<c>&lt;module id&gt;.&lt;key&gt;</c>).</summary>
    string WidgetId { get; }

    /// <summary>True when the widget can show data. It must be fast, it must honor the token, and it may await a store.</summary>
    /// <param name="services">A scope that the dashboard creates once for each load and shares between all checks.</param>
    /// <param name="cancellationToken">Canceled when the page closes or when the time limit of the check (2 seconds) ends.</param>
    /// <returns>False to hide the widget.</returns>
    ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken);
}
