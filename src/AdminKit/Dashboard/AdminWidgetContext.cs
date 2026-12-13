namespace AdminKit;

/// <summary>
/// What a dashboard widget knows about its own place. The dashboard gives it to a widget as a
/// cascading value: <c>[CascadingParameter] AdminWidgetContext? Context</c>.
/// </summary>
/// <param name="id">The full widget ID, <c>&lt;module id&gt;.&lt;key&gt;</c>.</param>
/// <param name="timeZone">The dashboard time zone.</param>
/// <param name="parameters">The parameters that the host set for the widget; never null.</param>
public sealed class AdminWidgetContext(string id, TimeZoneInfo timeZone, IReadOnlyDictionary<string, object?> parameters)
{
    /// <summary>The full widget ID, <c>&lt;module id&gt;.&lt;key&gt;</c>.</summary>
    public string Id { get; } = id ?? throw new ArgumentNullException(nameof(id));

    /// <summary>The dashboard time zone (<see cref="AdminDashboardOptions.TimeZone"/>).</summary>
    public TimeZoneInfo TimeZone { get; } = timeZone ?? throw new ArgumentNullException(nameof(timeZone));

    /// <summary>The parameters that the host set for the widget, by name without case.</summary>
    public IReadOnlyDictionary<string, object?> Parameters { get; } = parameters ?? throw new ArgumentNullException(nameof(parameters));
}
