using AdminKit;
using AdminKit.Audit;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Cli;
using AdminKit.Data;
using AdminKit.Hosting;
using AdminKit.Roles;
using AdminKit.Security;
using AdminKit.Shell;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    /// no default keeps that scheme as its default.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configure">Sets the options. It must call <see cref="AdminKitOptions.UseNpgsql"/>.</param>
    /// <returns>The same services.</returns>
    /// <exception cref="InvalidOperationException">AddAdminKit was already called.</exception>
    public static IServiceCollection AddAdminKit(this IServiceCollection services, Action<AdminKitOptions> configure)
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

        services.AddSingleton<AdminKitDataSource>();
        services.AddSingleton<AdminUnitOfWork>();
        services.AddSingleton<IAdminUnitOfWork>(sp => sp.GetRequiredService<AdminUnitOfWork>());
        services.AddSingleton<AdminDbContextFactory>();
        services.AddSingleton<AdminKitMigrator>();
        services.AddSingleton<AdminKitPath>();
        services.AddHostedService<AdminKitStartupService>();

        // Permissions: the registry is frozen when the host is built; its errors stop the start.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp => AdminPermissionRegistry.Build(
            [.. AdminKitPermissions.All, .. sp.GetService<AdminKitTestModule>()?.Permissions ?? []],
            sp.GetService<AdminKitTestModule>() is { } module ? [module.PageAssembly] : []));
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
        services.AddSingleton(AdminMenu.CreateDefault());
        services.AddScoped<AdminPageCheck>();
        services.AddHttpContextAccessor();
        services.AddScoped<AdminAuthenticationState>();
        services.AddScoped<AdminContext>();
        services.AddScoped<IAdminContext>(sp => sp.GetRequiredService<AdminContext>());
        services.AddScoped<AdminCircuitSession>();
        services.AddSingleton<IAdminSessionStore, AdminSessionStore>();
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

        // Audit: the writer, the public log, the hook of the sign-in and account code, and the
        // retention job (it does nothing without AdminAuditOptions.RetentionDays).
        services.AddSingleton<AdminAuditWriter>();
        services.AddScoped<IAdminAuditLog, AdminAuditLog>();
        services.TryAddSingleton<IAdminAuthAuditHook, AdminAuthAuditHook>();
        services.TryAddSingleton<IAdminAuditStartCheck, AdminAuditStartCheck>();
        services.AddSingleton<AdminAuditRetentionService>();
        services.AddHostedService(sp => sp.GetRequiredService<AdminAuditRetentionService>());

        // Seams: the permissions feature (#5) replaces these registrations.
        services.TryAddSingleton<IAdminSecurityStamp, AdminSecurityStamp>();
        services.TryAddSingleton<IAdminSuperAdminRole, AdminSuperAdminRole>();

        return services;
    }
}
