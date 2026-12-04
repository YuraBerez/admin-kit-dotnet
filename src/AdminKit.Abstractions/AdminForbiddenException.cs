namespace AdminKit;

/// <summary>
/// The current admin may not do an action: <see cref="IAdminAuthorization.EnsurePermissionAsync"/>
/// failed. The admin shell shows a message for it and keeps the session.
/// </summary>
public sealed class AdminForbiddenException : Exception
{
    /// <summary>Creates the exception for a failed check.</summary>
    /// <param name="permission">The permission that was checked.</param>
    /// <param name="reason">Why the check failed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="permission"/> is null.</exception>
    public AdminForbiddenException(string permission, AdminForbiddenReason reason)
        : base($"The admin may not use the permission '{permission}': {reason}.")
    {
        ArgumentNullException.ThrowIfNull(permission);
        Permission = permission;
        Reason = reason;
    }

    /// <summary>The permission that was checked.</summary>
    public string Permission { get; }

    /// <summary>Why the check failed.</summary>
    public AdminForbiddenReason Reason { get; }
}
