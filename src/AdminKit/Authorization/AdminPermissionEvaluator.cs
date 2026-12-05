using System.Security.Claims;
using AdminKit.Data;
using Microsoft.Extensions.Logging;

namespace AdminKit.Authorization;

/// <summary>
/// The only place that decides a permission. Endpoint authorization, the router, the menu,
/// <c>AdminAuthorizeView</c> and <see cref="IAdminAuthorization"/> call it. The read path depends on
/// the unit of work, not on the caller: inside an active unit it reads the database in that
/// transaction (once per unit); outside it uses <see cref="AdminPermissionCache"/>.
/// </summary>
internal sealed partial class AdminPermissionEvaluator(
    AdminPermissionRegistry registry,
    IAdminRoleGrantStore store,
    AdminPermissionCache cache,
    AdminUnitOfWork unitOfWork,
    IAdminCodeRoleSync codeRoles,
    ILogger<AdminPermissionEvaluator> logger)
{
    private static readonly object UnitMemoKey = new();

    /// <summary>Checks a permission. Returns null when it is granted, else the reason.</summary>
    /// <param name="user">The principal; only its <c>AdminKit</c> identity counts.</param>
    /// <param name="isMfaSession">True when the session passed a multi-factor step.</param>
    /// <param name="permission">The permission name.</param>
    /// <param name="cancellationToken">Cancels the database read.</param>
    public async Task<AdminForbiddenReason?> CheckAsync(ClaimsPrincipal? user, bool isMfaSession, string permission, CancellationToken cancellationToken)
    {
        // 1. An admin of the AdminKit scheme.
        if (AdminSessionClaims.AdminIdentity(user) is not { } identity)
        {
            return AdminForbiddenReason.NotSignedIn;
        }

        // 2. A registered permission.
        if (registry.Find(permission) is not { } definition)
        {
            LogUnknownPermission(logger, permission);
            return AdminForbiddenReason.MissingPermission;
        }

        // 3. In the effective set. An ID that is not a GUID is not an admin account and has no roles.
        if (!Guid.TryParse(identity.FindFirst(ClaimTypes.NameIdentifier)!.Value, out var adminId)
            || !(await GetPermissionsAsync(adminId, cancellationToken).ConfigureAwait(false)).Contains(definition.Name))
        {
            return AdminForbiddenReason.MissingPermission;
        }

        // 4. A sensitive permission needs a multi-factor session.
        return definition.Sensitive && !isMfaSession ? AdminForbiddenReason.MfaRequired : null;
    }

    /// <summary>
    /// Checks the access rule of a routable page. Returns null when the page may open. A per-type
    /// page (<see cref="AdminPageAccess.UserType"/>) is denied: its check needs the route values
    /// (the other overload).
    /// </summary>
    public Task<AdminForbiddenReason?> CheckPageAsync(ClaimsPrincipal? user, bool isMfaSession, Type page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (RuleOf(page) is not { } rule)
        {
            return Task.FromResult<AdminForbiddenReason?>(AdminForbiddenReason.MissingPermission);
        }

        return rule.Access switch
        {
            AdminPageAccess.Anonymous => Task.FromResult<AdminForbiddenReason?>(null),
            AdminPageAccess.AnyAdmin => Task.FromResult(AdminSessionClaims.AdminIdentity(user) is null ? AdminForbiddenReason.NotSignedIn : (AdminForbiddenReason?)null),
            AdminPageAccess.Permission => CheckAsync(user, isMfaSession, rule.Permission!, cancellationToken),

            // Fail closed: a per-type page without route values, or a rule this method does not know.
            _ => Task.FromResult<AdminForbiddenReason?>(AdminForbiddenReason.MissingPermission),
        };
    }

    /// <summary>
    /// Checks the access rule of a routable page with its route values. A per-type page needs a
    /// signed-in admin, a route value <c>type</c> that is exactly (ordinal) a registered user type
    /// key, else it is not found, and the permission <c>users.&lt;key&gt;.&lt;verb&gt;</c> built from
    /// the registered key. A per-entity page does the same with the route value <c>entity</c> and
    /// the permission <c>entities.&lt;key&gt;.&lt;verb&gt;</c>.
    /// </summary>
    public async Task<AdminPageDecision> CheckPageAsync(ClaimsPrincipal? user, bool isMfaSession, Type page, IReadOnlyDictionary<string, object?> routeValues, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(routeValues);
        if (RuleOf(page) is not { Access: AdminPageAccess.UserType or AdminPageAccess.Entity } rule)
        {
            return AdminPageDecision.From(await CheckPageAsync(user, isMfaSession, page, cancellationToken).ConfigureAwait(false));
        }

        if (AdminSessionClaims.AdminIdentity(user) is null)
        {
            return AdminPageDecision.From(AdminForbiddenReason.NotSignedIn);
        }

        var (parameter, keys, module) = rule.Access == AdminPageAccess.Entity
            ? ("entity", registry.Entities, Entities.AdminEntityCatalog.ModuleId)
            : ("type", registry.UserTypes, Users.AdminUserTypeCatalog.ModuleId);
        if (!routeValues.TryGetValue(parameter, out var value) || value is not string text || !keys.TryGetValue(text, out var key))
        {
            return AdminPageDecision.NotFound;
        }

        var permission = $"{module}.{key}.{rule.UserTypeVerb}";
        return AdminPageDecision.From(await CheckAsync(user, isMfaSession, permission, cancellationToken).ConfigureAwait(false));
    }

    // The rule of a scanned page; else the rule is read again and errors deny the page (fail closed).
    private AdminPageRule? RuleOf(Type page)
    {
        if (registry.Pages.TryGetValue(page, out var rule))
        {
            return rule;
        }

        var errors = new List<string>();
        rule = AdminPageScanner.Read(page, registry.Find, errors);
        if (rule is null)
        {
            LogInvalidPage(logger, page.FullName, string.Join(" ", errors));
        }

        return rule;
    }

    /// <summary>The effective permission set of an admin, by the read path of the current unit of work.</summary>
    public async Task<IReadOnlySet<string>> GetPermissionsAsync(Guid adminId, CancellationToken cancellationToken)
    {
        if (unitOfWork.Current is { } unit)
        {
            var memo = (Dictionary<Guid, IReadOnlySet<string>>)unit.GetOrAddItem(UnitMemoKey, static () => new Dictionary<Guid, IReadOnlySet<string>>());
            if (!memo.TryGetValue(adminId, out var inUnit))
            {
                var codeRolesSyncedInUnit = await SyncCodeRolesAsync(cancellationToken).ConfigureAwait(false);
                inUnit = await LoadAsync(adminId, codeRolesSyncedInUnit, cancellationToken).ConfigureAwait(false);

                // A set without the code roles is not kept for the unit: the next check tries again.
                if (codeRolesSyncedInUnit)
                {
                    memo[adminId] = inUnit;
                }
            }

            return inUnit;
        }

        if (cache.TryGet(adminId, out var cached))
        {
            return cached;
        }

        // The sync clears the cache after it commits, so it runs before the generation is taken.
        var codeRolesSynced = await SyncCodeRolesAsync(cancellationToken).ConfigureAwait(false);
        var generation = cache.Generation;
        var permissions = await LoadAsync(adminId, codeRolesSynced, cancellationToken).ConfigureAwait(false);

        // A set without the code roles is not kept: the next check tries the sync again.
        if (codeRolesSynced)
        {
            cache.Store(adminId, permissions, generation);
        }

        return permissions;
    }

    /// <summary>Drops the set that the current unit read for <paramref name="adminId"/>; a role change in the unit calls it.</summary>
    public void ForgetInUnit(Guid adminId)
    {
        if (unitOfWork.Current is { } unit && unit.TryGetItem(UnitMemoKey, out var memo))
        {
            ((Dictionary<Guid, IReadOnlySet<string>>)memo!).Remove(adminId);
        }
    }

    /// <summary>The permissions of a built-in role, from code.</summary>
    public IReadOnlySet<string> BuiltInPermissions(Guid roleId)
    {
        IEnumerable<AdminPermissionDefinition> granted =
            roleId == AdminBuiltInRoleIds.SuperAdmin ? registry.Permissions.Values
            : roleId == AdminBuiltInRoleIds.Admin ? registry.Permissions.Values.Where(p => p.GrantTo.HasFlag(AdminBuiltInRoles.Admin))
            : roleId == AdminBuiltInRoleIds.Manager ? registry.Permissions.Values.Where(p => p.GrantTo.HasFlag(AdminBuiltInRoles.Manager))
            : [];
        return granted.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    // The first check of the process syncs the code roles. Until a sync works, code roles give
    // nothing (fail closed); built-in and custom roles do not need it.
    private Task<bool> SyncCodeRolesAsync(CancellationToken cancellationToken) => codeRoles.EnsureSyncedAsync(cancellationToken);

    private async Task<IReadOnlySet<string>> LoadAsync(Guid adminId, bool codeRolesSynced, CancellationToken cancellationToken)
    {
        var grants = await store.GetGrantsAsync(adminId, cancellationToken).ConfigureAwait(false);
        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in grants)
        {
            if (string.Equals(grant.Kind, AdminRoleKinds.BuiltIn, StringComparison.Ordinal))
            {
                permissions.UnionWith(BuiltInPermissions(grant.RoleId));
                continue;
            }

            if (!codeRolesSynced && string.Equals(grant.Kind, AdminRoleKinds.Code, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var name in grant.Permissions)
            {
                // A stored permission counts only while it is registered; SuperAdmin-only ones never count here.
                if (registry.Find(name) is { SuperAdminOnly: false })
                {
                    permissions.Add(name);
                }
                else
                {
                    LogStoredPermissionIgnored(logger, name, grant.RoleId);
                }
            }
        }

        return permissions;
    }

    [LoggerMessage(EventId = 20, Level = LogLevel.Error, Message = "AdminKit denied a check of the permission '{Permission}': it is not registered.")]
    private static partial void LogUnknownPermission(ILogger logger, string permission);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "AdminKit ignores the permission '{Permission}' of role {RoleId}: it is not registered or is for SuperAdmin only.")]
    private static partial void LogStoredPermissionIgnored(ILogger logger, string permission, Guid roleId);

    [LoggerMessage(EventId = 22, Level = LogLevel.Error, Message = "AdminKit denied the page {Page}: {Errors}")]
    private static partial void LogInvalidPage(ILogger logger, string? page, string errors);
}
