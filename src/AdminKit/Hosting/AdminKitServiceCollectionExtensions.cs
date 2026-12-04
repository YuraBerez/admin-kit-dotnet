using AdminKit;
using AdminKit.Auth;
using AdminKit.Cli;
using AdminKit.Data;
using AdminKit.Hosting;
using AdminKit.Security;
using AdminKit.Shell;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MudBlazor.Services;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers AdminKit in the host's services.</summary>
public static class AdminKitServiceCollectionExtensions
{
    /// <summary>
    /// Registers AdminKit: its options (checked when the host starts), its database access, the
    /// <c>AdminKit</c> cookie scheme and policy, the Razor components and the start tasks. Call it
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

        services.AddAuthentication().AddCookie(AdminKitAuthentication.Scheme, AdminKitAuthentication.ConfigureCookie);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<AuthenticationOptions>, AdminKitDefaultScheme>());
        services.AddAuthorization(o => o.AddPolicy(
            AdminKitAuthentication.Policy,
            p => p.AddAuthenticationSchemes(AdminKitAuthentication.Scheme).RequireAuthenticatedUser()));

        services.AddRazorComponents().AddInteractiveServerComponents();
        services.AddMudServices();
        services.AddLocalization();
        services.AddSingleton(AdminMenu.CreateDefault());
        services.AddHttpContextAccessor();
        services.AddScoped<AdminAuthenticationState>();
        services.AddScoped<AdminContext>();
        services.AddScoped<IAdminContext>(sp => sp.GetRequiredService<AdminContext>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<CircuitHandler, AdminCircuitHandler>());

        services.TryAddSingleton(TimeProvider.System);
        services.AddDataProtection();
        services.AddHostedService<AdminKitKeyPersistenceCheck>();
        services.AddSingleton<IAdminPasswordHasher, AdminPasswordHasher>();
        services.AddSingleton<IAdminTotpVerifier, AdminTotp>();
        services.AddSingleton<AdminTotpSecretProtector>();
        services.AddSingleton<AdminCredentialService>();
        services.AddSingleton<AdminAccountCommands>();

        // Seams: the permissions (#5) and audit (#6) features replace these registrations.
        services.TryAddSingleton<IAdminSecurityStamp, AdminSecurityStamp>();
        services.TryAddSingleton<IAdminSuperAdminRole, AdminSuperAdminRoleWithoutRoles>();
        services.TryAddSingleton<IAdminAuthAuditHook, NoOpAdminAuthAuditHook>();

        return services;
    }
}
