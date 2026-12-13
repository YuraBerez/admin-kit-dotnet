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

    /// <summary>Read the audit log: granted to Admin, not to Manager (decision Q4); sensitive, because entries hold IP addresses and personal data.</summary>
    public const string AuditRead = "audit.read";

    /// <summary>See the health checks of the host and the AdminKit version on the dashboard: granted to Admin; check names and descriptions can show the infrastructure.</summary>
    public const string SystemHealth = "system.health";
}
