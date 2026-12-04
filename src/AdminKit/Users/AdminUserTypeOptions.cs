namespace AdminKit;

/// <summary>The settings of one app user type, set in <see cref="AdminKitBuilder.AddUserStore{TStore}"/>.</summary>
public sealed class AdminUserTypeOptions
{
    /// <summary>A strings key or the text of the plural name in the menu and the list title, for example "Customers". Required.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// The capabilities to use. Null (default): every capability that the store type implements. A
    /// flag that the store type does not implement stops the start. Use it to turn a capability off.
    /// </summary>
    public AdminUserCapabilities? Capabilities { get; set; }

    /// <summary>The fields of the user type, in display order.</summary>
    public IList<AdminUserField> Fields { get; } = [];

    /// <summary>The menu icon (SVG markup or path data), or null for the default icon.</summary>
    public string? Icon { get; set; }

    /// <summary>The position of the menu entry in the group Users.</summary>
    public int Order { get; set; }

    /// <summary>
    /// The timeout of one store call: 1 second to 5 minutes. The default is 30 seconds. The store
    /// must honor the cancellation token; AdminKit stops waiting at the timeout in any case.
    /// </summary>
    public TimeSpan StoreTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// True when the store tells the old address about a requested email change. The default is
    /// false. The store does the sending; AdminKit only shows and audits this value.
    /// </summary>
    public bool NotifiesOldEmail { get; set; }

    /// <summary>The resource type of the display name, the field labels, the choice labels and the store messages; null shows them as they are.</summary>
    internal Type? Strings { get; private set; }

    /// <summary>Shows <see cref="DisplayName"/>, the field labels, the choice labels and the store messages through these resources.</summary>
    /// <typeparam name="TResources">The marker type of a <c>.resx</c> file.</typeparam>
    /// <returns>These options.</returns>
    public AdminUserTypeOptions UseStrings<TResources>()
    {
        Strings = typeof(TResources);
        return this;
    }
}
