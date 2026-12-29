using AdminKit;
using AdminKit.Accounts;
using AdminKit.Actors;
using AdminKit.Audit;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Cli;
using AdminKit.Components;
using AdminKit.Data;
using AdminKit.Entities;
using AdminKit.Hosting;
using AdminKit.Modules;
using AdminKit.Roles;
using AdminKit.Security;
using AdminKit.Shell;
using AdminKit.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using MudBlazor.Services;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers AdminKit in the host's services.</summary>
public static class AdminKitServiceCollectionExtensions
{
    /// <summary>
    /// Registers AdminKit: its options (checked when the host starts), its database access, the
    /// <c>AdminKit</c> cookie scheme and policy, the permission registry and
    /// <see cref="IAdminAuthorization"/>, the Razor components and the start tasks. Call it
    /// once. It never sets the host's default scheme or policies; a host with exactly one scheme and
    /// no default keeps that scheme as its default. The built-in modules are registered here; add
    /// host modules on the returned builder (<see cref="AdminKitBuilder.AddModule{TModule}"/>).
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configure">Sets the options. It must select the database with <c>o.UsePostgreSql</c>, <c>o.UseSqlServer</c> or <c>o.UseSqlite</c> (packages <c>AdminKit.PostgreSql</c>, <c>AdminKit.SqlServer</c>, <c>AdminKit.Sqlite</c>).</param>
    /// <returns>The builder that registers modules.</returns>
    /// <exception cref="InvalidOperationException">AddAdminKit was already called.</exception>
    public static AdminKitBuilder AddAdminKit(this IServiceCollection services, Action<AdminKitOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        if (services.Any(d => d.ServiceType == typeof(AdminKitMarker)))
        {
            throw new InvalidOperationException(
                "services.AddAdminKit(...) was called more than once. Call it once and set all AdminKit options in that call.");
        }

        services.AddSingleton<AdminKitMarker>();
        services.AddOptions<AdminKitOptions>().Configure(configure).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AdminKitOptions>, AdminKitOptionsValidator>());

        AdminKitDataServices.Add(services);
        services.AddSingleton<AdminKitMigrator>();
        services.AddSingleton<AdminKitPath>();
        services.AddHostedService<AdminKitStartupService>();

        // Modules: the catalog freezes the modules when the host is built; the permission registry
        // reads its permissions and page assemblies. Their errors stop the start together.
        var modules = new AdminModuleSet(services);
        services.AddSingleton(modules);
        services.AddSingleton(sp => AdminModuleCatalog.Build(modules.Freeze(), sp.GetService<IHostEnvironment>()?.ApplicationName));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp =>
        {
            // The module catalog freezes the set, so no user type comes after this.
            var catalog = sp.GetRequiredService<AdminModuleCatalog>();
            return AdminUserTypeCatalog.Build(modules.UserTypes, catalog.UserTabs, catalog.Actions);
        });
        services.AddSingleton(sp =>
        {
            // The EF model checks run on start (AdminPermissionValidator), not here.
            var catalog = sp.GetRequiredService<AdminModuleCatalog>();
            return AdminEntityCatalog.Build(modules.Entities, catalog.MenuGroups.Select(g => g.Id), catalog.Actions, catalog.Permissions.Select(p => p.Name));
        });
        services.AddSingleton(sp =>
        {
            var catalog = sp.GetRequiredService<AdminModuleCatalog>();
            var userTypes = sp.GetRequiredService<AdminUserTypeCatalog>();
            var entities = sp.GetRequiredService<AdminEntityCatalog>();
            return AdminPermissionRegistry.Build(catalog.Permissions, catalog.PageAssemblies, userTypes.Types.Select(t => t.Key), entities.Entities.Select(e => e.Key));
        });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AdminKitOptions>, AdminPermissionValidator>());
        services.AddSingleton<AdminPermissionCache>();
        services.AddSingleton<IAdminRoleGrantStore, AdminRoleGrantStore>();
        services.AddSingleton<AdminCodeRoleSync>();
        services.AddSingleton<IAdminCodeRoleSync>(sp => sp.GetRequiredService<AdminCodeRoleSync>());
        services.AddSingleton<AdminPermissionEvaluator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, AdminPermissionHandler>());
        services.AddScoped<AdminAuthorization>();
        services.AddScoped<IAdminAuthorization>(sp => sp.GetRequiredService<AdminAuthorization>());

        // Role management: the services check rules E1 to E11 in their unit of work and write their audit entries in it.
        services.AddSingleton<AdminPermissionsChanged>();
        services.TryAddSingleton<IAdminRoleAuditHook, AdminRoleAuditHook>();
        services.AddScoped<AdminRoleAccess>();
        services.AddScoped<IAdminRoleService, AdminRoleService>();
        services.AddScoped<IAdminRoleAssignmentService, AdminRoleAssignmentService>();

        services.AddAuthentication().AddCookie(AdminKitAuthentication.Scheme, AdminKitAuthentication.ConfigureCookie);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<CookieAuthenticationOptions>, AdminKitCookieSetup>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<AuthenticationOptions>, AdminKitDefaultScheme>());
        services.AddAuthorization(o => o.AddPolicy(
            AdminKitAuthentication.Policy,
            p => p.AddAuthenticationSchemes(AdminKitAuthentication.Scheme).RequireAuthenticatedUser()));

        services.AddRazorComponents().AddInteractiveServerComponents();
        services.AddMudServices();
        services.AddLocalization();
        services.AddSingleton(sp => AdminMenu.Create(sp.GetRequiredService<AdminModuleCatalog>()));
        services.AddSingleton<AdminModuleStrings>();
        services.AddMemoryCache();
        services.AddSingleton(sp => new AdminWidgetCache(
            sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
            sp.GetRequiredService<IOptions<AdminKitOptions>>(),
            AdminDistributedStore.Create(sp, "AdminKit.AdminWidgetCache")));
        services.AddScoped<AdminDashboardTimeZone>();
        services.AddScoped(sp => new AdminFormat(sp.GetRequiredService<AdminDashboardTimeZone>()));
        services.AddSingleton(sp => new AdminActorNameCache(AdminDistributedStore.Create(sp, "AdminKit.AdminActorNameCache")));
        services.TryAddScoped<IAdminActorResolver, AdminActorResolver>();
        services.AddScoped<AdminActorLookup>();
        services.AddScoped<AdminActorDirectory>();
        services.AddScoped<IAdminDashboardPreferences, AdminDashboardPreferences>();
        services.AddScoped<AdminHealthReader>();
        services.AddScoped<AdminActionRunner>();
        services.AddScoped(sp => new AdminToast(sp.GetRequiredService<MudBlazor.ISnackbar>(), sp.GetRequiredService<IStringLocalizer<AdminKitStrings>>()));
        services.AddScoped(sp => new AdminConfirmDialog(sp.GetRequiredService<MudBlazor.IDialogService>(), sp.GetRequiredService<IStringLocalizer<AdminKitStrings>>()));
        services.AddScoped<AdminPageCheck>();
        services.AddHttpContextAccessor();
        services.AddScoped<AdminAuthenticationState>();
        services.AddScoped<AdminContext>();
        services.AddScoped<IAdminContext>(sp => sp.GetRequiredService<AdminContext>());
        services.AddScoped<IAdminChannel>(sp => sp.GetRequiredService<AdminContext>());
        services.AddScoped<AdminCircuitSession>();
        services.AddSingleton<IAdminSessionStore, AdminSessionStore>();
        services.AddSingleton<AdminSessionCache>();
        services.AddSingleton<IAdminSessionRegistry, AdminSessionRegistry>();
        services.AddSingleton<AdminSessionValidator>();
        services.AddSingleton<AdminSignInRateLimiter>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<CircuitHandler, AdminCircuitHandler>());

        services.TryAddSingleton(TimeProvider.System);
        services.AddDataProtection();
        services.AddHostedService<AdminKitKeyPersistenceCheck>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<KeyManagementOptions>, AdminKitKeyStoreSetup>());
        services.AddSingleton<AdminAccessFilter>();
        services.AddHostedService<AdminKitForwardedHeadersCheck>();
        services.AddSingleton<IAdminPasswordHasher, AdminPasswordHasher>();
        services.AddSingleton<IAdminTotpVerifier, AdminTotp>();
        services.AddSingleton<AdminTotpSecretProtector>();
        services.AddSingleton<AdminCredentialService>();
        services.AddSingleton<AdminEnrollmentService>();
        services.AddSingleton<AdminSignInService>();
        services.AddSingleton<AdminAccountCommands>();

        // Admin management, the one-time links and the own profile (#4 PR 4).
        services.AddScoped<IAdminManagementService, AdminManagementService>();
        services.AddScoped<IAdminSessionService, AdminSessionService>();
        services.AddScoped<AdminLinkService>();
        services.AddScoped<AdminProfileService>();

        // App users (#8): one service per scope; it calls the keyed store of a type in a child scope.
        services.AddScoped<IAdminUserService, AdminUserService>();
        services.AddScoped<AdminUserStatsReader>();
        services.AddSingleton<AdminUserValues>();

        // Host entities (#14): one service per scope; it reads the host context in a child scope.
        services.AddScoped<IAdminEntityService, AdminEntityService>();
        services.AddSingleton<AdminEntityValues>();
        services.AddSingleton<AdminEntityExportTickets>();

        // Audit: the writer, the public log, the hook of the sign-in and account code, and the
        // retention job (it does nothing without AdminAuditOptions.RetentionDays).
        services.AddSingleton<AdminAuditWriter>();
        services.AddScoped<IAdminAuditLog, AdminAuditLog>();
        services.TryAddSingleton<IAdminAuthAuditHook, AdminAuthAuditHook>();
        services.TryAddSingleton<IAdminAuditStartCheck, AdminAuditStartCheck>();
        services.AddSingleton<AdminAuditRetentionService>();
        services.AddHostedService(sp => sp.GetRequiredService<AdminAuditRetentionService>());
        services.AddScoped<IAdminAuditReader, AdminAuditReader>();

        // Seams: the permissions feature (#5) replaces these registrations.
        services.TryAddSingleton<IAdminSecurityStamp, AdminSecurityStamp>();
        services.TryAddSingleton<IAdminSuperAdminRole, AdminSuperAdminRole>();

        // Built-in modules first, in a fixed order; host modules follow on the builder.
        foreach (var module in AdminBuiltInModules.Create())
        {
            modules.Add(module, isBuiltIn: true);
        }

        return new AdminKitBuilder(services, modules);
    }
}
