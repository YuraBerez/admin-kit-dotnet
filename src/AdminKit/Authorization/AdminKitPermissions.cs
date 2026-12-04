namespace AdminKit.Authorization;

/// <summary>
/// The permission names of the built-in modules (<see cref="Modules.AdminBuiltInModules"/> registers
/// them). Their names are public API (ADR-0005).
/// </summary>
internal static class AdminKitPermissions
{
    public const string RolesManage = "roles.manage";

    public const string AdminsManage = "admins.manage";

    public const string SettingsManage = "settings.manage";
}
