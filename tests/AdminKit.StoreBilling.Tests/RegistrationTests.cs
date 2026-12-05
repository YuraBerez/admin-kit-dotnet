using AdminKit.StoreBilling.Pages;
using AdminKit.StoreBilling.Tabs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.StoreBilling.Tests;

/// <summary>The module definitions and <c>AddStoreBilling</c> (docs/plans/subscriptions.md sections 4 and 5).</summary>
public sealed class RegistrationTests
{
    [Fact]
    public void The_module_has_the_ID_billing()
    {
        var module = new BillingModule(BillingTestKit.Settings());

        Assert.Equal("billing", module.Id);
        Assert.Equal("BillingTitle", module.DisplayName);
    }

    [Fact]
    public void The_module_adds_the_three_permissions_with_their_grants_and_MFA_flags()
    {
        var builder = Configure();

        Assert.Equal(
            [
                ("billing.read", "BillingPermissionRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager, false),
                ("billing.grant", "BillingPermissionGrant", AdminBuiltInRoles.Admin, true),
                ("billing.catalog", "BillingPermissionCatalog", AdminBuiltInRoles.None, true),
            ],
            builder.Permissions);
    }

    [Fact]
    public void The_module_adds_its_strings_pages_menu_group_and_catalog_item()
    {
        var builder = Configure();

        Assert.Equal(typeof(BillingStrings), builder.Strings);
        Assert.Equal([typeof(BillingModule).Assembly], builder.Pages);
        Assert.Equal([("billing", "BillingTitle", builder.Groups[0].Icon, 1200)], builder.Groups);
        Assert.NotNull(builder.Groups[0].Icon);
        Assert.Equal([(typeof(CatalogPage), "BillingCatalogTitle", (string?)"billing", 1)], builder.MenuItems);
    }

    [Fact]
    public void The_module_adds_the_subscriptions_tab_for_the_mapped_user_type_and_no_widget_or_action()
    {
        var builder = Configure();

        Assert.Equal([(typeof(SubscriptionsTab), "BillingSubscriptionsTab", "billing.read", (string?)"customer")], builder.UserTabs);
        Assert.Equal(0, builder.Others);
    }

    [Fact]
    public void Each_mapped_user_type_gets_its_own_tab_component_type()
    {
        var options = new AdminStoreBillingOptions();
        for (var i = 0; i < 8; i++)
        {
            options.MapUserType($"type{i}", $"subject{i}");
        }

        var builder = Configure(options.Build());

        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"type{i}"), builder.UserTabs.Select(t => t.UserType));
        Assert.Equal(8, builder.UserTabs.Select(t => t.Component).Distinct().Count());
        Assert.All(builder.UserTabs, t => Assert.True(typeof(SubscriptionsTab).IsAssignableFrom(t.Component) && !t.Component.IsAbstract));
        Assert.Equal(typeof(SubscriptionsTab), builder.UserTabs[0].Component);
    }

    [Fact]
    public void Without_a_mapped_user_type_the_module_adds_no_tab()
    {
        Assert.Empty(Configure(new AdminStoreBillingOptions().Build()).UserTabs);
    }

    [Fact]
    public void The_module_registers_its_services()
    {
        var settings = BillingTestKit.Settings();
        var builder = Configure(settings);

        Assert.Contains(builder.Services, d => d.ServiceType == typeof(BillingService) && d.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(builder.Services, d => d.ServiceType == typeof(BillingSettings) && ReferenceEquals(d.ImplementationInstance, settings));
        Assert.Contains(builder.Services, d => d.ServiceType == typeof(IValidateOptions<AdminKitOptions>) && d.ImplementationType == typeof(BillingStartCheck));
    }

    [Fact]
    public void AddStoreBilling_runs_configure_at_once_and_adds_the_module()
    {
        var services = new ServiceCollection();
        var adminKit = services.AddAdminKit(o => o.UseNpgsql("Host=localhost;Database=unused"));
        var calls = 0;

        var result = adminKit.AddStoreBilling(b =>
        {
            calls++;
            b.MapUserType("customer", "account");
        });

        Assert.Same(adminKit, result);
        Assert.Equal(1, calls);
        var settings = (BillingSettings)services.Single(d => d.ServiceType == typeof(BillingSettings)).ImplementationInstance!;
        Assert.Equal("account", settings.SubjectTypes["customer"]);
        Assert.Contains(services, d => d.ServiceType == typeof(BillingService));
    }

    [Fact]
    public void AddStoreBilling_lets_a_rule_error_of_configure_through()
    {
        var adminKit = new ServiceCollection().AddAdminKit(o => o.UseNpgsql("Host=localhost;Database=unused"));

        Assert.Throws<ArgumentException>(() => adminKit.AddStoreBilling(b => b.MapUserType("Bad")));
        Assert.Throws<ArgumentOutOfRangeException>(() => adminKit.AddStoreBilling(b => b.OperationTimeout = TimeSpan.Zero));
    }

    [Fact]
    public void AddStoreBilling_refuses_null_arguments()
    {
        var adminKit = new ServiceCollection().AddAdminKit(o => o.UseNpgsql("Host=localhost;Database=unused"));

        Assert.Throws<ArgumentNullException>(() => AdminKitBuilderStoreBillingExtensions.AddStoreBilling(null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() => adminKit.AddStoreBilling(null!));
    }

    private static RecordingModuleBuilder Configure(BillingSettings? settings = null)
    {
        var builder = new RecordingModuleBuilder("billing");
        new BillingModule(settings ?? BillingTestKit.Settings()).Configure(builder);
        return builder;
    }
}
