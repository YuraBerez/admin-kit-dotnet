using AdminKit.Authorization;
using AdminKit.Data;
using Microsoft.Extensions.Logging;

namespace AdminKit.Roles;

/// <summary>A committed change of roles or assignments. #7 makes these records public events.</summary>
internal abstract record AdminRoleEvent;

/// <summary>A role was created, changed, deleted, converted or synced.</summary>
/// <param name="RoleId">The role.</param>
/// <param name="RoleName">The role name.</param>
/// <param name="Action">The audit action, for example <c>roles.update</c>.</param>
internal sealed record AdminRoleChanged(Guid RoleId, string RoleName, string Action) : AdminRoleEvent;

/// <summary>The roles of an admin changed.</summary>
/// <param name="AdminId">The admin.</param>
/// <param name="Added">The roles added, sorted.</param>
/// <param name="Removed">The roles removed, sorted.</param>
internal sealed record AdminRolesAssigned(Guid AdminId, IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed) : AdminRoleEvent
{
    public bool Equals(AdminRolesAssigned? other) =>
        other is not null && AdminId == other.AdminId && Added.SequenceEqual(other.Added) && Removed.SequenceEqual(other.Removed);

    public override int GetHashCode() => AdminId.GetHashCode();
}

/// <summary>
/// The internal notification after a committed role change. It clears the permission cache, moves
/// its generation, then tells every subscriber (open admin layouts and <c>AdminAuthorizeView</c>
/// check again). A rollback drops it, so nothing runs for a change that did not commit.
/// </summary>
internal sealed partial class AdminPermissionsChanged(AdminPermissionCache cache, ILogger<AdminPermissionsChanged> logger)
{
    /// <summary>Raised after the commit of a role change, on the thread that committed.</summary>
    public event EventHandler<AdminRoleEvent>? Changed;

    /// <summary>Publishes <paramref name="change"/> after the outermost commit of the current unit, or now without a unit.</summary>
    public void AfterCommit(AdminUnitOfWork unitOfWork, AdminRoleEvent change)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(change);
        if (unitOfWork.Current is { } unit)
        {
            unit.OnCommitted(() => Publish(change));
        }
        else
        {
            Publish(change);
        }
    }

    private void Publish(AdminRoleEvent change)
    {
        cache.Invalidate();
        if (Changed is not { } handlers)
        {
            return;
        }

        // One failing subscriber (for example a disposed circuit) does not stop the others.
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<AdminRoleEvent>>())
        {
            try
            {
                handler(this, change);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogSubscriberFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(EventId = 40, Level = LogLevel.Error, Message = "A subscriber of the AdminKit permission change notification failed.")]
    private static partial void LogSubscriberFailed(ILogger logger, Exception exception);
}
