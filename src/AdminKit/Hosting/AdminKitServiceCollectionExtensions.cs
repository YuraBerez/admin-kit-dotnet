using AdminKit;
using AdminKit.Data;
using AdminKit.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers AdminKit in the host's services.</summary>
public static class AdminKitServiceCollectionExtensions
{
    /// <summary>
    /// Registers AdminKit: its options (checked when the host starts), its database access and the
    /// start tasks. Call it once.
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
        services.AddHostedService<AdminKitStartupService>();

        return services;
    }
}
