using AdminKit;
using AdminKit.FeatureFlags;
using AdminKit.Hosting;
using Microsoft.Extensions.Configuration;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Reads the AdminKit feature flags in a process without the admin (a worker or a job).</summary>
public static class FeatureFlagReaderServiceCollectionExtensions
{
    /// <summary>
    /// Applies the overrides of the AdminKit feature flags in this process, with no admin UI, no admin
    /// sign-in and no writes. Use the same declarations as the web host. The database user needs only
    /// read access to the overrides table. Do not call it next to <c>AddAdminKit</c>; the web host uses
    /// <c>AddFeatureFlags</c>.
    /// </summary>
    /// <param name="services">The services of the process.</param>
    /// <param name="configuration">The configuration builder of the process; call it after every other source.</param>
    /// <param name="database">Selects the database: <c>o.UsePostgreSql</c>, <c>o.UseSqlServer</c> or <c>o.UseSqlite</c>.</param>
    /// <param name="configure">Declares the keys and the live options (the same as in the web host).</param>
    /// <returns>The services.</returns>
    /// <exception cref="InvalidOperationException">AdminKit or the feature flags are already added.</exception>
    public static IServiceCollection AddAdminKitFeatureFlagReader(
        this IServiceCollection services,
        IConfigurationBuilder configuration,
        Action<AdminKitOptions> database,
        Action<AdminFeatureFlagsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(d => d.ServiceType == typeof(AdminKitMarker)))
        {
            throw new InvalidOperationException(
                "AddAdminKitFeatureFlagReader is for a process without the admin. With AddAdminKit, use AddAdminKit(...).AddFeatureFlags(...).");
        }

        var flags = new AdminFeatureFlagsBuilder();
        configure(flags);
        services.AddOptions<AdminKitOptions>().Configure(database);
        AdminKitDataServices.Add(services);
        FlagsRegistration.AddShared(services, configuration, flags, flags.Build(readerMode: true));
        return services;
    }
}
