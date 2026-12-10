using AdminKit.FeatureFlags;
using Microsoft.Extensions.Configuration;

namespace AdminKit;

/// <summary>Adds the feature flags module to AdminKit.</summary>
public static class AdminKitBuilderFeatureFlagsExtensions
{
    /// <summary>
    /// Adds the feature flags (module ID <c>flags</c>, permissions <c>flags.view</c> and
    /// <c>flags.manage</c>, the second needs an MFA session). Admins can change only the keys that
    /// <paramref name="configure"/> declares. The overrides are stored in the AdminKit database and go
    /// into the configuration through a source that this call adds to <paramref name="configuration"/>:
    /// call it after every other configuration source. Each process reads the overrides every
    /// <see cref="AdminFeatureFlagsBuilder.ReloadInterval"/>.
    /// </summary>
    /// <param name="builder">The AdminKit builder.</param>
    /// <param name="configuration">The configuration builder of the host, for example <c>builder.Configuration</c>.</param>
    /// <param name="configure">Declares the keys, the rules and the live options.</param>
    /// <returns>The AdminKit builder.</returns>
    /// <exception cref="InvalidOperationException">The feature flags are already added.</exception>
    public static AdminKitBuilder AddFeatureFlags(this AdminKitBuilder builder, IConfigurationBuilder configuration, Action<AdminFeatureFlagsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(configure);
        var flags = new AdminFeatureFlagsBuilder();
        configure(flags);
        FlagsRegistration.AddShared(builder.Services, configuration, flags, flags.Build(readerMode: false));
        return builder.AddModule(new FlagsModule());
    }
}
