using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AdminKit.Roles;

/// <summary>A role in the role picker.</summary>
/// <param name="Id">The role ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind">One of <see cref="AdminRoleKinds"/>.</param>
/// <param name="Description">The description.</param>
/// <param name="Assignable">The caller may add or remove it (E6, E8). The picker disables the other roles.</param>
internal sealed record AdminAssignableRole(Guid Id, string Name, string Kind, string? Description, bool Assignable);

/// <summary>
/// The roles of admins: the seam for the admin pages and invitations (#4). Every method runs in
/// <see cref="IAdminUnitOfWork.ExecuteAsync{T}"/> and joins the caller's unit.
/// </summary>
internal interface IAdminRoleAssignmentService
{
    /// <summary>The role IDs of an admin. Needs <c>admins.manage</c>.</summary>
    Task<IReadOnlyList<Guid>> GetRolesAsync(Guid adminId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every role, with the flag that the caller may add or remove it (E6, E8), for the role picker.
    /// Needs <c>admins.manage</c>. Convenience only: <see cref="SetRolesAsync"/> checks again.
    /// </summary>
    Task<IReadOnlyList<AdminAssignableRole>> ListAssignableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the roles of <paramref name="adminId"/> equal to <paramref name="roleIds"/> (rules E1, E6 to E9).
    /// A change renews the admin's security stamp, so the admin signs in again (decision Q4).
    /// It locks the SuperAdmin role row first and then writes the admin row (the stamp). In a unit
    /// that also writes the admin row, call it before that write.
    /// </summary>
    Task SetRolesAsync(Guid adminId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default);

    /// <summary>Invitation create: the current admin may give these roles (E1, E6, E8).</summary>
    Task EnsureCanAssignAsync(IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Invitation accept (anonymous request): the inviter is active, holds <c>admins.manage</c> and may
    /// still give every role (E6, E8), by the inviter's current set in the database. No MFA check.
    /// </summary>
    Task EnsureInviterCanAssignAsync(Guid inviterId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// E9 for deactivate and delete (#4): throws <see cref="AdminRoleException"/> with
    /// <see cref="AdminRoleError.LastSuperAdmin"/> when <paramref name="adminId"/> is the last active
    /// admin with the SuperAdmin role. It locks the SuperAdmin role row until the unit ends, so two
    /// parallel calls cannot both pass.
    /// <para>
    /// Lock order: call it before any write to the admin row in the unit (for example
    /// <c>is_active</c> or the security stamp). <see cref="SetRolesAsync"/> takes the SuperAdmin row
    /// lock first and then writes the admin row; a unit that takes the two locks the other way round
    /// can deadlock with it (PostgreSQL error 40P01).
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">No unit of work is active: the check and the write must be in one transaction.</exception>
    Task EnsureNotLastSuperAdminAsync(Guid adminId, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
internal sealed class AdminRoleAssignmentService(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    AdminRoleAccess access,
    IAdminSecurityStamp stamps,
    IAdminRoleAuditHook audit,
    AdminPermissionsChanged changes,
    TimeProvider time) : IAdminRoleAssignmentService
{
    private const string Permission = AdminKitPermissions.AdminsManage;

    public Task<IReadOnlyList<Guid>> GetRolesAsync(Guid adminId, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync<IReadOnlyList<Guid>>(async ct =>
        {
            await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                return await context.RoleAssignments.AsNoTracking().Where(a => a.AdminId == adminId).Select(a => a.RoleId).ToListAsync(ct).ConfigureAwait(false);
            }
        }, cancellationToken);

    public Task<IReadOnlyList<AdminAssignableRole>> ListAssignableAsync(CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync<IReadOnlyList<AdminAssignableRole>>(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);   // E1
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var callerIsSuperAdmin = await IsActiveSuperAdminAsync(context, caller.Id, ct).ConfigureAwait(false);
                var roles = await context.Roles.AsNoTracking().Include(r => r.Permissions).ToListAsync(ct).ConfigureAwait(false);
                return [.. roles
                    .Select(r => new AdminAssignableRole(r.Id, r.Name, r.Kind, r.Description,
                        AdminRoleRules.FirstMissing(access.SetOf(r), caller.Set) is null                         // E6
                        && AdminRoleRules.CanChangeSuperAdmin(callerIsSuperAdmin, [r.Id])))                      // E8
                    .OrderBy(r => r.Kind != AdminRoleKinds.BuiltIn)
                    .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
            }
        }, cancellationToken);

    public Task SetRolesAsync(Guid adminId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                // Every assignment change runs one at a time: the reads below (the caller's set too)
                // see the commits of every change before it, also a parallel removal of the caller's SuperAdmin role.
                await LockSuperAdminRoleAsync(context, ct).ConfigureAwait(false);
                var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);   // E1

                if (!await context.Admins.AnyAsync(a => a.Id == adminId, ct).ConfigureAwait(false))
                {
                    throw new AdminRoleException(AdminRoleError.AdminNotFound, "The admin does not exist.", adminId.ToString());
                }

                var current = await context.RoleAssignments.Where(a => a.AdminId == adminId).ToListAsync(ct).ConfigureAwait(false);
                var currentIds = current.Select(a => a.RoleId).ToHashSet();
                var added = roleIds.Except(currentIds).Order().ToList();
                var removed = currentIds.Except(roleIds).Order().ToList();
                if (added.Count == 0 && removed.Count == 0)
                {
                    return true;
                }

                var roles = await LoadRolesAsync(context, [.. roleIds, .. currentIds], ct).ConfigureAwait(false);
                foreach (var id in added.Concat(removed))                                            // E6
                {
                    access.EnsureSubset(access.SetOf(roles[id]), caller.Set, "E6");
                }

                access.EnsureSubset(await access.SetOfAdminAsync(adminId, ct).ConfigureAwait(false), caller.Set, "E7");   // E7
                await EnsureMayChangeSuperAdminAsync(context, caller.Id, access.Actor.Id, added.Concat(removed), ct).ConfigureAwait(false); // E8
                if (removed.Contains(AdminBuiltInRoleIds.SuperAdmin))                               // E9
                {
                    await EnsureNotLastAsync(context, adminId, ct).ConfigureAwait(false);
                }

                var now = time.GetUtcNow();
                context.RoleAssignments.RemoveRange(current.Where(a => removed.Contains(a.RoleId)));
                context.RoleAssignments.AddRange(added.Select(id => new AdminRoleAssignment
                {
                    AdminId = adminId,
                    RoleId = id,
                    AssignedAt = now,
                    AssignedBy = access.Actor.Id,
                }));
                try
                {
                    await context.SaveChangesAsync(ct).ConfigureAwait(false);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
                {
                    // A role that was deleted after the read above.
                    throw new AdminRoleException(AdminRoleError.NotFound, "A role does not exist.", innerException: ex);
                }

                // Decision Q4: the admin signs in again. The live check, not the stamp, gives the immediate effect.
                await stamps.RenewAsync(adminId, ct).ConfigureAwait(false);
                access.Forget(adminId);

                await audit.OnRolesAssignedAsync(new AdminRoleAssignmentChange(access.Actor, adminId,
                    Names(roles, currentIds), Names(roles, roleIds)), ct).ConfigureAwait(false);
                changes.AfterCommit(unitOfWork, new AdminRolesAssigned(adminId, added, removed));
                return true;
            }
        }, cancellationToken);
    }

    public Task EnsureCanAssignAsync(IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);   // E1
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var roles = await LoadRolesAsync(context, roleIds, ct).ConfigureAwait(false);
                foreach (var id in roleIds.Order())                                                 // E6
                {
                    access.EnsureSubset(access.SetOf(roles[id]), caller.Set, "E6");
                }

                await EnsureMayChangeSuperAdminAsync(context, caller.Id, access.Actor.Id, roleIds, ct).ConfigureAwait(false); // E8
                return true;
            }
        }, cancellationToken);
    }

    public Task EnsureInviterCanAssignAsync(Guid inviterId, IReadOnlySet<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var inviter = inviterId.ToString();

            // A deactivated or deleted inviter has an empty set.
            var set = await access.SetOfAdminAsync(inviterId, ct).ConfigureAwait(false);
            if (!set.Contains(Permission))
            {
                throw access.Deny(inviter, Permission, "invitation accept");
            }

            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var roles = await context.Roles.AsNoTracking().Include(r => r.Permissions).Where(r => roleIds.Contains(r.Id)).ToListAsync(ct).ConfigureAwait(false);
                if (roles.Count != roleIds.Count)
                {
                    throw access.Deny(inviter, Permission, "invitation accept: a role no longer exists");
                }

                foreach (var role in roles.OrderBy(r => r.Id))                                     // E6
                {
                    if (AdminRoleRules.FirstMissing(access.SetOf(role), set) is { } missing)
                    {
                        throw access.Deny(inviter, missing, "E6 (invitation accept)");
                    }
                }

                await EnsureMayChangeSuperAdminAsync(context, inviterId, inviter, roleIds, ct).ConfigureAwait(false); // E8
                return true;
            }
        }, cancellationToken);
    }

    public async Task EnsureNotLastSuperAdminAsync(Guid adminId, CancellationToken cancellationToken = default)
    {
        // A lock without the write in the same transaction protects nothing.
        if (unitOfWork.Current is null)
        {
            throw new InvalidOperationException("EnsureNotLastSuperAdminAsync runs only inside IAdminUnitOfWork.ExecuteAsync, with the change that it checks.");
        }

        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await LockSuperAdminRoleAsync(context, cancellationToken).ConfigureAwait(false);
            await EnsureNotLastAsync(context, adminId, cancellationToken).ConfigureAwait(false);
        }
    }

    // Spike P4: FromSql with FOR UPDATE holds the row lock in the unit's transaction.
    private static async Task LockSuperAdminRoleAsync(AdminKitDbContext context, CancellationToken cancellationToken) =>
        await context.Roles.FromSql($"SELECT * FROM admin.roles WHERE id = {AdminBuiltInRoleIds.SuperAdmin} FOR UPDATE").AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);

    // Call after LockSuperAdminRoleAsync in the same transaction: a parallel change waits, then counts again.
    private static async Task EnsureNotLastAsync(AdminKitDbContext context, Guid adminId, CancellationToken cancellationToken)
    {
        var activeSuperAdmins = context.RoleAssignments
            .Where(a => a.RoleId == AdminBuiltInRoleIds.SuperAdmin && context.Admins.Any(admin => admin.Id == a.AdminId && admin.IsActive));
        if (await activeSuperAdmins.AnyAsync(a => a.AdminId == adminId, cancellationToken).ConfigureAwait(false)
            && !await activeSuperAdmins.AnyAsync(a => a.AdminId != adminId, cancellationToken).ConfigureAwait(false))
        {
            throw new AdminRoleException(AdminRoleError.LastSuperAdmin, "At least one active admin must keep the SuperAdmin role.", adminId.ToString());
        }
    }

    private async Task EnsureMayChangeSuperAdminAsync(AdminKitDbContext context, Guid callerId, string actor, IEnumerable<Guid> changed, CancellationToken cancellationToken)
    {
        var list = changed.ToList();
        if (!list.Contains(AdminBuiltInRoleIds.SuperAdmin))
        {
            return;
        }

        var callerIsSuperAdmin = await IsActiveSuperAdminAsync(context, callerId, cancellationToken).ConfigureAwait(false);
        if (!AdminRoleRules.CanChangeSuperAdmin(callerIsSuperAdmin, list))
        {
            throw access.Deny(actor, Permission, "E8");
        }
    }

    private static Task<bool> IsActiveSuperAdminAsync(AdminKitDbContext context, Guid adminId, CancellationToken cancellationToken) =>
        context.RoleAssignments.AnyAsync(
            a => a.AdminId == adminId && a.RoleId == AdminBuiltInRoleIds.SuperAdmin && context.Admins.Any(admin => admin.Id == a.AdminId && admin.IsActive),
            cancellationToken);

    private static async Task<Dictionary<Guid, AdminRole>> LoadRolesAsync(AdminKitDbContext context, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var roles = await context.Roles.AsNoTracking().Include(r => r.Permissions)
            .Where(r => ids.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, cancellationToken)
            .ConfigureAwait(false);
        if (ids.Where(id => !roles.ContainsKey(id)).Select(id => (Guid?)id).FirstOrDefault() is { } missing)
        {
            throw new AdminRoleException(AdminRoleError.NotFound, "A role does not exist.", missing.ToString());
        }

        return roles;
    }

    private static List<string> Names(Dictionary<Guid, AdminRole> roles, IEnumerable<Guid> ids) =>
        [.. ids.Select(id => roles[id].Name).Order(StringComparer.Ordinal)];
}
