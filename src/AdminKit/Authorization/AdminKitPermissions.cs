namespace AdminKit.Authorization;

/// <summary>The permissions of the built-in modules. Their names are public API (ADR-0005).</summary>
internal static class AdminKitPermissions
{
    public const string RolesManage = "roles.manage";

    public const string AdminsManage = "admins.manage";

    public const string SettingsManage = "settings.manage";

    public static IReadOnlyList<AdminPermissionDefinition> All { get; } =
    [
        new(RolesManage, "roles", "PermissionRolesManage", Sensitive: true, SuperAdminOnly: true),
        new(AdminsManage, "admins", "PermissionAdminsManage", Sensitive: true, SuperAdminOnly: true),
        new(SettingsManage, "settings", "PermissionSettingsManage", Sensitive: true, SuperAdminOnly: true),
    ];
}
