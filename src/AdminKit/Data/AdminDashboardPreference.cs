namespace AdminKit.Data;

/// <summary>
/// A row of <c>admin.dashboard_layout</c>: the own place of one dashboard widget for one admin
/// (ADR-0017). The host options stay the base layer; a row only hides a widget or moves it.
/// </summary>
internal sealed class AdminDashboardPreference
{
    /// <summary>The longest widget ID.</summary>
    public const int WidgetIdMaxLength = 200;

    public Guid AdminId { get; set; }

    public required string WidgetId { get; set; }

    /// <summary>True when the admin hid the widget.</summary>
    public bool Hidden { get; set; }

    /// <summary>The rank in the visible list of the admin at the time of the save.</summary>
    public int? Position { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
