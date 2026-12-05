using AdminKit.StoreBilling.Pages;
using AdminKit.StoreBilling.Tabs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MudBlazor;

namespace AdminKit.StoreBilling;

/// <summary>The billing module (ID <c>billing</c>, routes under <c>/billing</c>).</summary>
internal sealed class BillingModule(BillingSettings settings) : IAdminModule
{
    public const string ModuleId = "billing";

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
            .AddMenuItem<CatalogPage>("BillingCatalogTitle", ModuleId, order: 1);
        if (settings.DeadLetterStore is { } deadLetters)
        {
            builder.AddMenuItem<DeadLettersPage>("BillingDeadLettersTitle", ModuleId, order: 2);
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
    }
}
