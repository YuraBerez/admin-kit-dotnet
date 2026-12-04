namespace AdminKit.Auth;

/// <summary>
/// The SuperAdmin role as the account code needs it (create the first admin, the setup token).
/// <c>AdminKit.Authorization.AdminSuperAdminRole</c> implements it on <c>admin_roles</c>. Both
/// methods run inside the caller's unit of work.
/// </summary>
internal interface IAdminSuperAdminRole
{
    /// <summary>Gives <paramref name="adminId"/> the SuperAdmin role.</summary>
    Task AssignAsync(Guid adminId, string assignedBy, CancellationToken cancellationToken);

    /// <summary>True when at least one active admin has the SuperAdmin role.</summary>
    Task<bool> AnyActiveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Locks the SuperAdmin role row until the unit ends (the lock of the last-SuperAdmin check), so
    /// a later <see cref="AnyActiveAsync"/> in the unit sees every parallel change. Call it before
    /// any write to an admin row in the unit.
    /// </summary>
    /// <exception cref="InvalidOperationException">No unit of work is active.</exception>
    Task LockAsync(CancellationToken cancellationToken);
}
