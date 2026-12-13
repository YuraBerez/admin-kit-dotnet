using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdminKit.Sample.Orders;

/// <summary>
/// The sample module: ID <c>sample</c>, the permissions <c>sample.orders.read</c> (granted to the
/// built-in role Admin) and <c>sample.customers.flag</c> (sensitive, granted to nobody), an overview
/// page with a menu item, a user tab, a dashboard widget and the action "Flag customer".
/// </summary>
public sealed class SampleModule : IAdminModule
{
    /// <summary>The module ID, also the first segment of its routes.</summary>
    public const string ModuleId = "sample";

    /// <summary>Read the orders: the page, the tab and the widget.</summary>
    public const string ReadPermission = "sample.orders.read";

    /// <summary>Flag a customer. Sensitive: the admin needs an MFA session.</summary>
    public const string FlagPermission = "sample.customers.flag";

    /// <summary>The action ID. It is also the audit action name.</summary>
    public const string FlagAction = "sample.customers.flag";

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public string DisplayName => "Sample module";

    /// <inheritdoc />
    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .AddPermission(ReadPermission, "Read the orders of the sample module", AdminBuiltInRoles.Admin)
            .AddPermission(FlagPermission, "Flag a customer for review", AdminBuiltInRoles.None, sensitive: true)
            .AddPages(typeof(SampleModule).Assembly)
            .AddMenuGroup(ModuleId, "Sample", order: 10)
            .AddMenuItem<OrdersPage>("Orders", ModuleId)
            .AddMenuItem<UiKitPage>("UI kit", ModuleId, order: 1)
            .AddUserTab<CustomerOrdersTab>("Orders", ReadPermission, userType: "customer")
            .AddKeyedDashboardWidget<OpenOrdersWidget>("orders", "Orders", ReadPermission)
            .AddAction(new AdminActionDefinition<AdminUserRef>
            {
                Id = FlagAction,
                Title = "Flag customer",
                Permission = FlagPermission,
                Scope = AdminActionScope.RowAndBulk,
                RequiresReason = true,
                UserType = "customer",
                RunAsync = static async (context, cancellationToken) =>
                {
                    var orders = context.Services.GetRequiredService<SampleOrderBook>();
                    return await orders.FlagAsync(context.Target.UserId, cancellationToken).ConfigureAwait(false)
                        ? AdminActionResult.Success(after: new { Flagged = true })
                        : AdminActionResult.Failure("The customer is already flagged.");
                },
            });

        builder.Services.TryAddScoped<SampleOrderBook>();
    }
}
