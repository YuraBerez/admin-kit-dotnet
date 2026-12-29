using AdminKit.StoreBilling.Pages;
using AdminKit.StoreBilling.Tabs;
using AdminKit.StoreBilling.Widgets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MudBlazor;

namespace AdminKit.StoreBilling;

/// <summary>The billing module (ID <c>billing</c>, routes under <c>/billing</c>).</summary>
internal sealed class BillingModule(BillingSettings settings) : IAdminModule
{
    public const string ModuleId = "billing";

    /// <summary>The widget keys; the widget IDs are <c>billing.&lt;key&gt;</c> (docs/dashboard.md).</summary>
    public const string ActiveWidgetKey = "active";
    public const string ActivityWidgetKey = "activity";
    public const string TrialsWidgetKey = "trials";
    public const string DeadLettersWidgetKey = "dead-letters";

    public string Id => ModuleId;

    public string DisplayName => "BillingTitle";

    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .UseStrings<BillingStrings>()
            .AddPermission(BillingPermissions.Read, "BillingPermissionRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager)
            .AddPermission(BillingPermissions.Grant, "BillingPermissionGrant", AdminBuiltInRoles.Admin, sensitive: true)
            .AddPermission(BillingPermissions.Catalog, "BillingPermissionCatalog", AdminBuiltInRoles.None, sensitive: true)
            .AddPages(typeof(BillingModule).Assembly)
            .AddMenuGroup(ModuleId, "BillingTitle", Icons.Material.Outlined.CardMembership, 1200)
            .AddMenuItem<CatalogPage>("BillingCatalogTitle", ModuleId, order: 1)
            .AddKeyedDashboardWidget<ActiveSubscriptionsWidget>(ActiveWidgetKey, "BillingWidgetActive", BillingPermissions.Read, order: 100, width: AdminWidgetWidth.TwoThirds)
            .AddKeyedDashboardWidget<SubscriptionActivityWidget>(ActivityWidgetKey, "BillingWidgetActivity", BillingPermissions.Read, order: 110, width: AdminWidgetWidth.Full)
            .AddKeyedDashboardWidget<TrialConversionWidget>(TrialsWidgetKey, "BillingWidgetTrials", BillingPermissions.Read, order: 120, width: AdminWidgetWidth.Third);
        // The statistics widgets need the optional ISubscriptionStatisticsQueries of the host's store (StoreBilling.Entitlements 1.1.0).
        foreach (var key in new[] { ActiveWidgetKey, ActivityWidgetKey, TrialsWidgetKey })
        {
            builder.Services.AddSingleton<IAdminWidgetAvailability>(new BillingWidgetAvailability($"{ModuleId}.{key}", BillingService.StatisticsAvailable));
        }

        if (settings.DeadLetterStore is { } deadLetters)
        {
            builder.AddMenuItem<DeadLettersPage>("BillingDeadLettersTitle", ModuleId, order: 2);
            builder.AddKeyedDashboardWidget<DeadLettersWidget>(DeadLettersWidgetKey, "BillingWidgetDeadLetters", BillingPermissions.Read, order: 130, width: AdminWidgetWidth.Third);
            builder.Services.AddScoped(typeof(IAdminBillingDeadLetterStore), deadLetters);
        }

        foreach (var userType in settings.UserTypes)
        {
            // A component is a tab once per user type (AdminKit V16); V17 checks each mapped type.
            builder.AddUserTab<SubscriptionsTab>("BillingSubscriptionsTab", BillingPermissions.Read, userType);
        }

        builder.Services.AddSingleton(settings);
        builder.Services.TryAddScoped<BillingService>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AdminKitOptions>, BillingStartCheck>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, BillingSchemaCheck>());
    }
}
