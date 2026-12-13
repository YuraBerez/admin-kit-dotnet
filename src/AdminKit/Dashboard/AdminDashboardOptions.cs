namespace AdminKit;

/// <summary>
/// The dashboard options, <see cref="AdminKitOptions.Dashboard"/>. A problem stops the start with a
/// message that names it.
/// </summary>
public sealed class AdminDashboardOptions
{
    /// <summary>The shortest cache time that <see cref="CacheDuration"/> allows.</summary>
    internal static readonly TimeSpan MinCacheDuration = TimeSpan.FromMinutes(1);

    /// <summary>The longest cache time that <see cref="CacheDuration"/> allows.</summary>
    internal static readonly TimeSpan MaxCacheDuration = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, AdminWidgetSettings> _widgets = new(StringComparer.Ordinal);

    /// <summary>
    /// The time zone for the days, weeks and months of the widgets, as an IANA ID such as
    /// <c>"Europe/Kyiv"</c> (a Windows ID also works on Windows). Widgets read it from
    /// <see cref="AdminDashboardTimeZone"/>. An unknown ID stops the start. The default is <c>"UTC"</c>.
    /// </summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>
    /// How long <see cref="AdminWidgetCache"/> keeps a result: 1 to 5 minutes. A value outside the
    /// range stops the start. The default is 2 minutes.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The settings by widget ID, in the order of the calls.</summary>
    internal IReadOnlyDictionary<string, AdminWidgetSettings> Widgets => _widgets;

    /// <summary>
    /// Sets a widget. Many calls for one ID change the same settings. An ID that no widget has
    /// stops the start; the message lists the known IDs.
    /// </summary>
    /// <param name="id">The full widget ID, <c>&lt;module id&gt;.&lt;key&gt;</c>, for example <c>"users.new"</c>.</param>
    /// <param name="configure">Sets the settings.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    public AdminDashboardOptions Widget(string id, Action<AdminWidgetSettings> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(configure);
        if (!_widgets.TryGetValue(id, out var settings))
        {
            _widgets[id] = settings = new AdminWidgetSettings();
        }

        configure(settings);
        return this;
    }
}
