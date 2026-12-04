using AdminKit.Authorization;
using AdminKit.Data;
using Microsoft.Extensions.Logging;

namespace AdminKit.Roles;

/// <summary>
/// The caller side of the role rules, for the role services of one scope. Every set comes from the
/// database in the active unit of work (the evaluator's in-unit path), never from the cache.
/// </summary>
internal sealed partial class AdminRoleAccess(
    IAdminAuthorization authorization,
    IAdminContext context,
    AdminPermissionEvaluator evaluator,
    AdminPermissionRegistry registry,
    ILogger<AdminRoleAccess> logger)
{
    public AdminActor Actor => context.Actor;

    /// <summary>
    /// E1: the caller holds <paramref name="permission"/> (sensitive, so with an MFA session). Then
    /// returns the caller's ID and effective set. Must run inside a unit of work. The check also runs
    /// the lazy code role sync, before the caller writes a role (plan, note for PR 3).
    /// </summary>
    public async Task<(Guid Id, IReadOnlySet<string> Set)> EnsureCallerAsync(string permission, CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(permission, cancellationToken).ConfigureAwait(false);

        // The check above passed, so the actor is an admin with a GUID ID.
        var id = Guid.Parse(context.Actor.Id);
        return (id, await evaluator.GetPermissionsAsync(id, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>E4 to E7: throws when <paramref name="set"/> has a permission that <paramref name="callerSet"/> does not.</summary>
    public void EnsureSubset(IEnumerable<string> set, IReadOnlySet<string> callerSet, string rule)
    {
        if (AdminRoleRules.FirstMissing(set, callerSet) is { } missing)
        {
            throw Deny(Actor.Id, missing, rule);
        }
    }

    /// <summary>Logs a denied role management call and returns the exception to throw.</summary>
    public AdminForbiddenException Deny(string actor, string permission, string rule)
    {
        LogDenied(logger, actor, permission, rule);
        return new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission);
    }

    /// <summary>The permissions that <paramref name="role"/> gives: the code set of a built-in role, else its stored set.</summary>
    public IReadOnlySet<string> SetOf(AdminRole role)
    {
        ArgumentNullException.ThrowIfNull(role);
        return string.Equals(role.Kind, AdminRoleKinds.BuiltIn, StringComparison.Ordinal)
            ? evaluator.BuiltInPermissions(role.Id)
            : AdminRoleRules.Effective(role.Permissions.Select(p => p.Permission), registry);
    }

    /// <summary>The effective set of an admin, from the database in the active unit.</summary>
    public Task<IReadOnlySet<string>> SetOfAdminAsync(Guid adminId, CancellationToken cancellationToken) =>
        evaluator.GetPermissionsAsync(adminId, cancellationToken);

    /// <summary>Drops the sets that the unit read for these admins, after their roles changed in it.</summary>
    public void Forget(params Guid[] adminIds)
    {
        foreach (var id in adminIds)
        {
            evaluator.ForgetInUnit(id);
        }
    }

    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "AdminKit denied a role change to the actor {Actor}: rule {Rule}, permission '{Permission}'.")]
    private static partial void LogDenied(ILogger logger, string actor, string permission, string rule);
}
