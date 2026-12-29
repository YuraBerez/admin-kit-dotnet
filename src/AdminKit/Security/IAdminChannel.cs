namespace AdminKit.Security;

/// <summary>
/// The channel of the current call (for example <c>mcp</c>), or null for the UI. Separate from
/// <see cref="IAdminContext"/>, so the audit log still gets it when an application decorates
/// <see cref="IAdminContext"/>.
/// </summary>
internal interface IAdminChannel
{
    /// <summary>A known channel value of a token principal; null otherwise.</summary>
    string? Via { get; }
}
