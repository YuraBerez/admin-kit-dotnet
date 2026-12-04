using AdminKit.Authorization;
using AdminKit.Data;

namespace AdminKit.Roles;

/// <summary>
/// The pure rules of role management (permissions plan, section 5). The services read the data in
/// their unit of work and ask these methods; E1 (the caller's permission), E9 (last SuperAdmin) and
/// E10 (assigned role) need the database and stay in the services.
/// </summary>
internal static class AdminRoleRules
{
    public const int MaxNameLength = AdminCodeRoleRules.MaxNameLength;

    private static readonly string[] BuiltInNames =
        [AdminBuiltInRoleIds.SuperAdminName, AdminBuiltInRoleIds.AdminName, AdminBuiltInRoleIds.ManagerName];

    /// <summary>E2: only a custom role is edited.</summary>
    public static bool CanEdit(string kind) => string.Equals(kind, AdminRoleKinds.Custom, StringComparison.Ordinal);

    /// <summary>E2: a custom role, or a code role that is no longer declared in code (decision Q2), is deleted.</summary>
    public static bool CanDelete(string kind, DateTimeOffset? codeRemovedAt) =>
        CanEdit(kind) || (string.Equals(kind, AdminRoleKinds.Code, StringComparison.Ordinal) && codeRemovedAt is not null);

    /// <summary>E3: every permission is registered and not SuperAdmin only. Returns the first error, or null.</summary>
    public static AdminRoleException? CheckPermissions(IEnumerable<string> permissions, AdminPermissionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(registry);
        foreach (var permission in permissions.Order(StringComparer.Ordinal))
        {
            switch (registry.Find(permission))
            {
                case null:
                    return new AdminRoleException(AdminRoleError.UnknownPermission, $"The permission '{permission}' is not registered.", permission);
                case { SuperAdminOnly: true }:
                    return new AdminRoleException(AdminRoleError.SuperAdminOnlyPermission, $"The permission '{permission}' is for SuperAdmin only.", permission);
            }
        }

        return null;
    }

    /// <summary>E4 to E7: the first permission of <paramref name="set"/> that the caller does not hold, or null.</summary>
    public static string? FirstMissing(IEnumerable<string> set, IReadOnlySet<string> callerSet)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(callerSet);
        return set.Order(StringComparer.Ordinal).FirstOrDefault(p => !callerSet.Contains(p));
    }

    /// <summary>E8: only a SuperAdmin adds or removes the SuperAdmin role.</summary>
    public static bool CanChangeSuperAdmin(bool callerIsSuperAdmin, IEnumerable<Guid> changedRoles)
    {
        ArgumentNullException.ThrowIfNull(changedRoles);
        return callerIsSuperAdmin || !changedRoles.Contains(AdminBuiltInRoleIds.SuperAdmin);
    }

    /// <summary>
    /// E11 without the uniqueness (that needs the database): trimmed, 1 to 64 characters, not a
    /// built-in name and not the name of a code role declared in this process (any case).
    /// </summary>
    public static AdminRoleException? CheckName(string? name, IEnumerable<string> codeRoleNames, out string trimmed)
    {
        ArgumentNullException.ThrowIfNull(codeRoleNames);
        trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return new AdminRoleException(AdminRoleError.NameEmpty, "The role name is empty.");
        }

        if (trimmed.Length > MaxNameLength)
        {
            return new AdminRoleException(AdminRoleError.NameTooLong, $"The role name is longer than {MaxNameLength} characters.", trimmed);
        }

        if (BuiltInNames.Contains(trimmed, StringComparer.OrdinalIgnoreCase) || codeRoleNames.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
        {
            return new AdminRoleException(AdminRoleError.NameReserved, $"The role name '{trimmed}' is reserved for a built-in or code role.", trimmed);
        }

        return null;
    }

    /// <summary>The permissions that a stored set gives: registered and not SuperAdmin only (as the evaluator counts them).</summary>
    public static IReadOnlySet<string> Effective(IEnumerable<string> stored, AdminPermissionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(registry);
        return stored.Where(p => registry.Find(p) is { SuperAdminOnly: false }).ToHashSet(StringComparer.Ordinal);
    }
}
