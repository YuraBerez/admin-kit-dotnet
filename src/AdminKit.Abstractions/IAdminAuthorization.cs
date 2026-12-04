namespace AdminKit;

/// <summary>
/// Checks a permission for the actor of <see cref="IAdminContext"/>. A sensitive permission also
/// needs a session that passed a multi-factor step. The check reads current data, so a role
/// change takes effect without a new sign-in. Inside an active <see cref="IAdminUnitOfWork"/> it
/// reads the database in that transaction and uses no cache. Call
/// <see cref="EnsurePermissionAsync"/> first in every service method that changes data.
/// </summary>
public interface IAdminAuthorization
{
    /// <summary>Returns true when the current admin has <paramref name="permission"/>.</summary>
    /// <param name="permission">A registered permission name, for example <c>roles.manage</c>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>True when the permission is granted.</returns>
    Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default);

    /// <summary>
    /// Throws <see cref="AdminForbiddenException"/> when <see cref="HasPermissionAsync"/> would
    /// return false.
    /// </summary>
    /// <param name="permission">A registered permission name, for example <c>roles.manage</c>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>A task that completes when the permission is granted.</returns>
    /// <exception cref="AdminForbiddenException">The permission is not granted.</exception>
    Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default);
}
