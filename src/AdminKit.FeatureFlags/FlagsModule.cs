using AdminKit.FeatureFlags.Pages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MudBlazor;

namespace AdminKit.FeatureFlags;

/// <summary>The permission names of the feature flags module.</summary>
internal static class FlagsPermissions
{
    /// <summary>Read the flags page.</summary>
    public const string View = "flags.view";

    /// <summary>Set and reset overrides. Sensitive: an MFA session.</summary>
    public const string Manage = "flags.manage";
}

/// <summary>The module of the feature flags (ID <c>flags</c>): the permissions, the page and the menu item.</summary>
internal sealed class FlagsModule : IAdminModule
{
    public const string ModuleId = "flags";

    public string Id => ModuleId;

    public string DisplayName => "FlagsTitle";

    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .UseStrings<FlagsStrings>()
            .AddPermission(FlagsPermissions.View, "FlagsPermissionView", AdminBuiltInRoles.Admin)
            .AddPermission(FlagsPermissions.Manage, "FlagsPermissionManage", AdminBuiltInRoles.None, sensitive: true)
            .AddPages(typeof(FlagsModule).Assembly)
            .AddMenuItem<FlagsPage>("FlagsTitle", "admin", Icons.Material.Outlined.Flag, 150);
        builder.Services.TryAddSingleton<FlagRuleRunner>();
        builder.Services.TryAddSingleton<IAdminFeatureFlagRuleEvaluator, FlagRuleEvaluator>();
        builder.Services.TryAddScoped<IFlagWriter, FlagsWriter>();
        builder.Services.TryAddScoped<FlagChecks>();
        builder.Services.TryAddScoped<FlagsService>();
        builder.Services.TryAddScoped<DynamicKeysService>();

        // The tools for AdminKit.Mcp, as data (no reference to that package). A host with no AddMcp never reads them.
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<AdminKit.ToolSources.IAdminMcpToolSource, Mcp.FlagsMcpToolSource>());
    }
}

/// <summary>The registrations that the web host and a worker share.</summary>
internal static class FlagsRegistration
{
    public static void AddShared(IServiceCollection services, IConfigurationBuilder configuration, AdminFeatureFlagsBuilder flags, FlagsSettings settings)
    {
        if (services.Any(d => d.ServiceType == typeof(FlagsSettings)))
        {
            throw new InvalidOperationException(
                "AdminKit feature flags are already added. Call AddFeatureFlags (web host) or AddAdminKitFeatureFlagReader (worker) once.");
        }

        var provider = new FlagsConfigurationProvider();
        configuration.Add(new FlagsConfigurationSource(provider));
        services.AddSingleton(settings);
        services.AddSingleton<IAdminFeatureFlagCatalog, FlagCatalog>();
        services.AddSingleton(provider);
        services.AddSingleton(sp => new FlagsConfiguration(sp.GetRequiredService<IConfiguration>(), provider));
        services.AddSingleton<FlagsStore>();
        services.AddSingleton<IFlagRowReader>(sp => sp.GetRequiredService<FlagsStore>());
        services.AddSingleton<FlagsStartCheck>();
        services.AddSingleton<FlagsPoller>();
        services.AddSingleton<RemoteConfigBody>();
        services.AddHostedService(sp => sp.GetRequiredService<FlagsPoller>());
        services.TryAddSingleton(TimeProvider.System);
        flags.RegisterServices(services);
    }
}
