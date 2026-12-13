namespace AdminKit;

/// <summary>
/// The host settings of one dashboard widget, set with <see cref="AdminDashboardOptions.Widget"/>.
/// A value that the host does not set keeps what the module gave the widget.
/// </summary>
public sealed class AdminWidgetSettings
{
    /// <summary>False hides the widget for every admin. The component is not created. The default is true.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The position of the widget; lower first. Null keeps the order of the module.</summary>
    public int? Order { get; set; }

    /// <summary>The width of the widget. Null keeps the width of the module.</summary>
    public AdminWidgetWidth? Width { get; set; }

    /// <summary>
    /// Values for the <c>[Parameter]</c> properties of the widget component, by property name. A name
    /// without a matching public <c>[Parameter]</c> property stops the start. The widget can also
    /// read them from <see cref="AdminWidgetContext.Parameters"/>.
    /// </summary>
    public IDictionary<string, object?> Parameters { get; } = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
}
