using AdminKit.Authorization;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AdminKit.Roles;

/// <summary>A role in the roles list.</summary>
/// <param name="Id">The role ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">The description.</param>
/// <param name="Kind">One of <see cref="AdminRoleKinds"/>.</param>
/// <param name="PermissionCount">The permissions it gives (built-in: from code; else stored).</param>
/// <param name="AdminCount">The admins that have it.</param>
/// <param name="Version">The concurrency token for an edit or delete.</param>
/// <param name="RemovedFromCode">A code role that is no longer declared in code.</param>
/// <param name="CodeRoleConflict">A custom role with the name of a declared code role: the code role is not applied.</param>
internal sealed record AdminRoleSummary(
    Guid Id, string Name, string? Description, string Kind, int PermissionCount, int AdminCount, int Version, bool RemovedFromCode, bool CodeRoleConflict);

/// <summary>A role with its permissions, for the role editor.</summary>
/// <param name="Id">The role ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">The description.</param>
/// <param name="Kind">One of <see cref="AdminRoleKinds"/>.</param>
/// <param name="Version">The concurrency token for an edit or delete.</param>
/// <param name="RemovedFromCode">A code role that is no longer declared in code.</param>
/// <param name="CodeRoleConflict">A custom role with the name of a declared code role.</param>
/// <param name="Permissions">Sorted. Built-in: from code. Else stored, also names that are no longer registered.</param>
/// <param name="AdminCount">The admins that have it.</param>
internal sealed record AdminRoleDetails(
    Guid Id, string Name, string? Description, string Kind, int Version, bool RemovedFromCode, bool CodeRoleConflict, IReadOnlyList<string> Permissions, int AdminCount);

/// <summary>
/// Creates, edits and deletes roles. Every method runs in <see cref="IAdminUnitOfWork.ExecuteAsync{T}"/>
/// (it joins the caller's unit) and needs <c>roles.manage</c> with an MFA session (E1).
/// </summary>
internal interface IAdminRoleService
{
    Task<IReadOnlyList<AdminRoleSummary>> ListAsync(CancellationToken cancellationToken = default);

    Task<AdminRoleDetails?> GetAsync(Guid roleId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The permissions that the caller may put in a role (E3, E4): registered, not SuperAdmin only and
    /// in the caller's effective set, sorted by module and name. For the permission picker only; the
    /// writes check again.
    /// </summary>
    Task<IReadOnlyList<AdminPermissionDefinition>> GetGrantablePermissionsAsync(CancellationToken cancellationToken = default);

    Task<Guid> CreateAsync(string name, string? description, IReadOnlySet<string> permissions, CancellationToken cancellationToken = default);

    Task UpdateAsync(Guid roleId, int version, string name, string? description, IReadOnlySet<string> permissions, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid roleId, int version, CancellationToken cancellationToken = default);

    /// <summary>Makes a code role that is no longer declared in code a custom role.</summary>
    Task ConvertToCustomAsync(Guid roleId, int version, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
internal sealed class AdminRoleService(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    AdminRoleAccess access,
    AdminPermissionRegistry registry,
    IAdminRoleAuditHook audit,
    AdminPermissionsChanged changes,
    IOptions<AdminKitOptions> options,
    TimeProvider time) : IAdminRoleService
{
    private const string Permission = AdminKitPermissions.RolesManage;

    public Task<IReadOnlyList<AdminRoleSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync<IReadOnlyList<AdminRoleSummary>>(async ct =>
        {
            await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var rows = await context.Roles.AsNoTracking()
                    .Select(r => new
                    {
                        Role = r,
                        Permissions = r.Permissions.Count,
                        Admins = context.RoleAssignments.Count(a => a.RoleId == r.Id),
                    })
                    .ToListAsync(ct)
                    .ConfigureAwait(false);
                var codeNames = CodeRoleNames();
                return [.. rows
                    .Select(r => new AdminRoleSummary(
                        r.Role.Id, r.Role.Name, r.Role.Description, r.Role.Kind,
                        IsBuiltIn(r.Role) ? access.SetOf(r.Role).Count : r.Permissions,
                        r.Admins, r.Role.Version, r.Role.CodeRemovedAt is not null, IsConflict(r.Role, codeNames)))
                    .OrderBy(r => r.Kind != AdminRoleKinds.BuiltIn)
                    .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
            }
        }, cancellationToken);

    public Task<AdminRoleDetails?> GetAsync(Guid roleId, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync<AdminRoleDetails?>(async ct =>
        {
            await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var role = await context.Roles.AsNoTracking().Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == roleId, ct).ConfigureAwait(false);
                if (role is null)
                {
                    return null;
                }

                var admins = await context.RoleAssignments.CountAsync(a => a.RoleId == roleId, ct).ConfigureAwait(false);
                IEnumerable<string> permissions = IsBuiltIn(role) ? access.SetOf(role) : role.Permissions.Select(p => p.Permission);
                return new AdminRoleDetails(role.Id, role.Name, role.Description, role.Kind, role.Version, role.CodeRemovedAt is not null,
                    IsConflict(role, CodeRoleNames()), [.. permissions.Order(StringComparer.Ordinal)], admins);
            }
        }, cancellationToken);

    public Task<IReadOnlyList<AdminPermissionDefinition>> GetGrantablePermissionsAsync(CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync<IReadOnlyList<AdminPermissionDefinition>>(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);
            return [.. registry.Permissions.Values
                .Where(p => !p.SuperAdminOnly && caller.Set.Contains(p.Name))
                .OrderBy(p => p.ModuleId, StringComparer.Ordinal)
                .ThenBy(p => p.Name, StringComparer.Ordinal)];
        }, cancellationToken);

    public Task<Guid> CreateAsync(string name, string? description, IReadOnlySet<string> permissions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);    // E1
            ThrowIf(AdminRoleRules.CheckPermissions(permissions, registry));                       // E3
            access.EnsureSubset(permissions, caller.Set, "E4");                                     // E4
            ThrowIf(AdminRoleRules.CheckName(name, CodeRoleNames(), out var trimmed));             // E11

            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                await EnsureNameFreeAsync(context, trimmed, null, ct).ConfigureAwait(false);
                var now = time.GetUtcNow();
                var role = new AdminRole
                {
                    Id = Guid.NewGuid(),
                    Name = trimmed,
                    NormalizedName = trimmed.ToUpperInvariant(),
                    Description = Clean(description),
                    Kind = AdminRoleKinds.Custom,
                    CreatedAt = now,
                    UpdatedAt = now,
                    UpdatedBy = access.Actor.Id,
                    Version = 1,
                };
                role.Permissions.AddRange(permissions.Order(StringComparer.Ordinal).Select(p => new AdminRolePermission { Permission = p }));
                context.Roles.Add(role);
                await SaveAsync(context, trimmed, ct).ConfigureAwait(false);

                await ChangedAsync(AdminRoleAuditActions.Create, role, null, AdminRoleSnapshot.Of(role), ct).ConfigureAwait(false);
                return role.Id;
            }
        }, cancellationToken);
    }

    public Task UpdateAsync(Guid roleId, int version, string name, string? description, IReadOnlySet<string> permissions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);    // E1
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var role = await FindAsync(context, roleId, ct).ConfigureAwait(false);
                if (!AdminRoleRules.CanEdit(role.Kind))                                            // E2
                {
                    throw ReadOnly(role);
                }

                EnsureVersion(role, version);
                ThrowIf(AdminRoleRules.CheckPermissions(permissions, registry));                   // E3
                access.EnsureSubset(permissions, caller.Set, "E4");                                 // E4
                access.EnsureSubset(access.SetOf(role), caller.Set, "E5");                          // E5
                ThrowIf(AdminRoleRules.CheckName(name, CodeRoleNames(), out var trimmed));         // E11
                await EnsureNameFreeAsync(context, trimmed, role.Id, ct).ConfigureAwait(false);

                var before = AdminRoleSnapshot.Of(role);
                var clean = Clean(description);
                var permissionsChanged = SetPermissions(role, permissions);
                if (!permissionsChanged && role.Name == trimmed && role.Description == clean)
                {
                    return true;
                }

                role.Name = trimmed;
                role.NormalizedName = trimmed.ToUpperInvariant();
                role.Description = clean;
                Touch(role);
                await SaveAsync(context, trimmed, ct).ConfigureAwait(false);

                await ChangedAsync(AdminRoleAuditActions.Update, role, before, AdminRoleSnapshot.Of(role), ct).ConfigureAwait(false);
                return true;
            }
        }, cancellationToken);
    }

    public Task DeleteAsync(Guid roleId, int version, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);    // E1
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                // The row lock makes a parallel assignment of this role wait, so the count below holds.
                await context.Roles.FromSql($"SELECT * FROM admin.roles WHERE id = {roleId} FOR UPDATE").AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
                var role = await FindAsync(context, roleId, ct).ConfigureAwait(false);
                if (!AdminRoleRules.CanDelete(role.Kind, role.CodeRemovedAt))                      // E2
                {
                    throw ReadOnly(role);
                }

                EnsureVersion(role, version);
                access.EnsureSubset(access.SetOf(role), caller.Set, "E5");                          // E5
                var admins = await context.RoleAssignments.CountAsync(a => a.RoleId == roleId, ct).ConfigureAwait(false);
                if (admins > 0)                                                                     // E10
                {
                    throw new AdminRoleException(AdminRoleError.Assigned,
                        $"The role '{role.Name}' is assigned to {admins} admin(s). Remove it from them first.", role.Name, admins);
                }

                var before = AdminRoleSnapshot.Of(role);
                context.Roles.Remove(role);
                await SaveAsync(context, role.Name, ct).ConfigureAwait(false);

                await ChangedAsync(AdminRoleAuditActions.Delete, role, before, null, ct).ConfigureAwait(false);
                return true;
            }
        }, cancellationToken);

    public Task ConvertToCustomAsync(Guid roleId, int version, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            var caller = await access.EnsureCallerAsync(Permission, ct).ConfigureAwait(false);    // E1
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var role = await FindAsync(context, roleId, ct).ConfigureAwait(false);
                if (!string.Equals(role.Kind, AdminRoleKinds.Code, StringComparison.Ordinal) || role.CodeRemovedAt is null)
                {
                    throw new AdminRoleException(AdminRoleError.NotRemovedFromCode,
                        $"Only a code role that is no longer declared in code can be converted; '{role.Name}' is not one.", role.Name);
                }

                // E11: the name is declared in code again, but this process did not sync yet (wait limit,
                // back-off, or a newer process synced). A custom role would block the code role (Q3).
                if (CodeRoleNames().Contains(role.Name, StringComparer.OrdinalIgnoreCase))
                {
                    throw new AdminRoleException(AdminRoleError.NameReserved,
                        $"The role '{role.Name}' is declared in code again; it is not converted.", role.Name);
                }

                EnsureVersion(role, version);
                access.EnsureSubset(access.SetOf(role), caller.Set, "E5");                          // E5

                var before = AdminRoleSnapshot.Of(role);
                role.Kind = AdminRoleKinds.Custom;
                role.CodeRemovedAt = null;
                Touch(role);
                await SaveAsync(context, role.Name, ct).ConfigureAwait(false);

                await ChangedAsync(AdminRoleAuditActions.Convert, role, before, AdminRoleSnapshot.Of(role), ct).ConfigureAwait(false);
                return true;
            }
        }, cancellationToken);

    private static bool IsBuiltIn(AdminRole role) => string.Equals(role.Kind, AdminRoleKinds.BuiltIn, StringComparison.Ordinal);

    private static bool IsConflict(AdminRole role, IReadOnlyList<string> codeNames) =>
        string.Equals(role.Kind, AdminRoleKinds.Custom, StringComparison.Ordinal) && codeNames.Contains(role.Name, StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<string> CodeRoleNames() => [.. options.Value.CodeRoles.Select(r => r.Name)];

    private static string? Clean(string? description) => string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static void ThrowIf(AdminRoleException? error)
    {
        if (error is not null)
        {
            throw error;
        }
    }

    private static AdminRoleException ReadOnly(AdminRole role) =>
        new(AdminRoleError.ReadOnly, $"The role '{role.Name}' is a {role.Kind} role and cannot be changed in the UI.", role.Name);

    private static void EnsureVersion(AdminRole role, int version)
    {
        if (role.Version != version)
        {
            throw Stale(role.Name, null);
        }
    }

    private static AdminRoleException Stale(string name, Exception? inner) =>
        new(AdminRoleError.Concurrency, "The role was changed by another admin. Reload.", name, innerException: inner);

    private static async Task<AdminRole> FindAsync(AdminKitDbContext context, Guid roleId, CancellationToken cancellationToken) =>
        await context.Roles.Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken).ConfigureAwait(false)
        ?? throw new AdminRoleException(AdminRoleError.NotFound, "The role does not exist.", roleId.ToString());

    private static async Task EnsureNameFreeAsync(AdminKitDbContext context, string name, Guid? self, CancellationToken cancellationToken)
    {
        var normalized = name.ToUpperInvariant();
        if (await context.Roles.AnyAsync(r => r.NormalizedName == normalized && r.Id != self, cancellationToken).ConfigureAwait(false))
        {
            throw Taken(name, null);
        }
    }

    private static AdminRoleException Taken(string name, Exception? inner) =>
        new(AdminRoleError.NameTaken, $"Another role has the name '{name}'.", name, innerException: inner);

    // A parallel create with the same name, or a parallel save of the same version, fails here.
    private static async Task SaveAsync(AdminKitDbContext context, string name, CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw Stale(name, ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw Taken(name, ex);
        }
    }

    private static bool SetPermissions(AdminRole role, IReadOnlySet<string> permissions)
    {
        var removed = role.Permissions.RemoveAll(p => !permissions.Contains(p.Permission));
        var missing = permissions.Except(role.Permissions.Select(p => p.Permission), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        role.Permissions.AddRange(missing.Select(p => new AdminRolePermission { RoleId = role.Id, Permission = p }));
        return removed > 0 || missing.Count > 0;
    }

    private void Touch(AdminRole role)
    {
        role.UpdatedAt = time.GetUtcNow();
        role.UpdatedBy = access.Actor.Id;
        role.Version++;
    }

    // The audit entry commits with the change; the cache clear and the notification run after the commit.
    private async Task ChangedAsync(string action, AdminRole role, AdminRoleSnapshot? before, AdminRoleSnapshot? after, CancellationToken cancellationToken)
    {
        await audit.OnRoleChangedAsync(new AdminRoleChange(action, access.Actor, role.Id, role.Name, before, after), cancellationToken).ConfigureAwait(false);
        changes.AfterCommit(unitOfWork, new AdminRoleChanged(role.Id, role.Name, action));
    }
}
