using AdminKit.Authorization;
using AdminKit.Shell;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Modules;

/// <summary>
/// The built-in modules. They use the same builder as host modules, with two internal extras only:
/// their pages are in the always-scanned <c>AdminKit</c> assembly (no <c>AddPages</c>), and they can
/// mark a permission SuperAdmin only.
/// </summary>
internal static class AdminBuiltInModules
{
    /// <summary>The built-in modules, in their fixed order.</summary>
    public static IReadOnlyList<IAdminModule> Create() => [new RolesModule(), new AdminsModule(), new SettingsModule(), new AuditModule(), new UsersModule(), new EntitiesModule(), new SystemModule()];

    /// <summary>The permissions of the built-in modules (a throwaway set; for tests and seams).</summary>
    public static IReadOnlyList<AdminPermissionDefinition> Permissions { get; } = BuildPermissions();

    private static AdminPermissionDefinition[] BuildPermissions()
    {
        var set = new AdminModuleSet(new ServiceCollection());
        foreach (var module in Create())
        {
            set.Add(module, isBuiltIn: true);
        }

        return [.. set.Entries.SelectMany(e => e.Permissions)];
    }

    private static AdminModuleBuilder Internal(IAdminModuleBuilder module) => (AdminModuleBuilder)module;

    /// <summary>Roles: custom roles and their permissions.</summary>
    private sealed class RolesModule : IAdminModule
    {
        public string Id => "roles";

        public string DisplayName => "ModuleRoles";

        public void Configure(IAdminModuleBuilder module)
        {
            module.UseStrings<AdminKitStrings>();
            Internal(module).AddSuperAdminPermission(AdminKitPermissions.RolesManage, "PermissionRolesManage");
            module.AddMenuItem<RoleList>("RolesTitle", AdminReservedIds.AdminGroup, Icons.Material.Outlined.AdminPanelSettings, 100);
        }
    }

    /// <summary>Admins: admin accounts, their roles and invitations.</summary>
    private sealed class AdminsModule : IAdminModule
    {
        public string Id => "admins";

        public string DisplayName => "ModuleAdmins";

        public void Configure(IAdminModuleBuilder module)
        {
            module.UseStrings<AdminKitStrings>();
            Internal(module).AddSuperAdminPermission(AdminKitPermissions.AdminsManage, "PermissionAdminsManage");
            module.AddMenuItem<AdminList>("AdminsTitle", AdminReservedIds.AdminGroup, Icons.Material.Outlined.People, 90);
        }
    }

    /// <summary>Settings of the admin.</summary>
    private sealed class SettingsModule : IAdminModule
    {
        public string Id => "settings";

        public string DisplayName => "ModuleSettings";

        public void Configure(IAdminModuleBuilder module)
        {
            module.UseStrings<AdminKitStrings>();
            Internal(module).AddSuperAdminPermission(AdminKitPermissions.SettingsManage, "PermissionSettingsManage");
        }
    }

    /// <summary>
    /// Users: the app user types. It records nothing itself; every <c>AddUserStore</c> call adds the
    /// permissions, the menu group and the menu link of a type (<see cref="AdminModuleSet.AddUserType"/>).
    /// </summary>
    private sealed class UsersModule : IAdminModule
    {
        public string Id => Users.AdminUserTypeCatalog.ModuleId;

        public string DisplayName => "ModuleUsers";

        public void Configure(IAdminModuleBuilder module) => module.UseStrings<AdminKitStrings>();
    }

    /// <summary>
    /// Entities: the host entities. It records nothing itself; every <c>AddEntity</c> call adds the
    /// permissions, the menu group and the menu link of an entity (<see cref="AdminModuleSet.AddEntity"/>).
    /// </summary>
    private sealed class EntitiesModule : IAdminModule
    {
        public string Id => Entities.AdminEntityCatalog.ModuleId;

        public string DisplayName => "ModuleEntities";

        public void Configure(IAdminModuleBuilder module) => module.UseStrings<AdminKitStrings>();
    }

    /// <summary>System: the health widget of the dashboard (it shows only when the host registers health checks).</summary>
    private sealed class SystemModule : IAdminModule
    {
        public string Id => "system";

        public string DisplayName => "ModuleSystem";

        public void Configure(IAdminModuleBuilder module)
        {
            module.UseStrings<AdminKitStrings>();
            module.AddPermission(AdminKitPermissions.SystemHealth, "PermissionSystemHealth", AdminBuiltInRoles.Admin, sensitive: true);
            module.AddKeyedDashboardWidget<SystemHealthWidget>("health", "WidgetSystemHealth", AdminKitPermissions.SystemHealth, order: 1000, width: AdminWidgetWidth.TwoThirds);
            module.Services.AddSingleton<IAdminWidgetAvailability>(new AdminHealthAvailability($"{Id}.health"));
        }
    }

    /// <summary>Audit: the read-only audit log page.</summary>
    private sealed class AuditModule : IAdminModule
    {
        public string Id => "audit";

        public string DisplayName => "ModuleAudit";

        public void Configure(IAdminModuleBuilder module)
        {
            module.UseStrings<AdminKitStrings>();
            module.AddPermission(AdminKitPermissions.AuditRead, "PermissionAuditRead", AdminBuiltInRoles.Admin, sensitive: true);
            module.AddMenuItem<AuditLog>("AuditTitle", AdminReservedIds.AdminGroup, Icons.Material.Outlined.History, 200);
        }
    }
}
