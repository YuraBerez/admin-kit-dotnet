using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Shell;
using AdminKit.TestModule;
using AdminKit.Tests.Modules;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Users;

public sealed class AdminUserRegistrationTests
{
    [Fact]
    public async Task The_capabilities_come_from_the_interfaces_of_the_store_type()
    {
        await using var kit = new UserTestKit();

        Assert.Equal(AdminUserCapabilities.EditProfile | AdminUserCapabilities.ChangeEmail | AdminUserCapabilities.ResetPassword | AdminUserCapabilities.Block, kit.Type("customer").Capabilities);
        Assert.Equal(AdminUserCapabilities.None, kit.Type("readonly").Capabilities);
    }

    [Fact]
    public async Task Each_type_registers_read_and_one_permission_per_capability_with_the_grants_and_mfa_rules()
    {
        await using var kit = new UserTestKit();
        var registry = kit.Services.GetRequiredService<AdminPermissionRegistry>();

        var customer = registry.Permissions.Values.Where(p => p.Name.StartsWith("users.customer.", StringComparison.Ordinal)).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();

        Assert.Equal(["users.customer.block", "users.customer.change_email", "users.customer.edit", "users.customer.read", "users.customer.reset_password"], customer.Select(p => p.Name));
        Assert.All(customer, p => Assert.Equal("users", p.ModuleId));
        Assert.Equal(AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager, registry.Find("users.customer.read")!.GrantTo);
        Assert.All(customer.Where(p => p.Name != "users.customer.read"), p => Assert.Equal(AdminBuiltInRoles.Admin, p.GrantTo));
        Assert.Equal(["users.customer.block", "users.customer.change_email", "users.customer.reset_password"], customer.Where(p => p.Sensitive).Select(p => p.Name));
        Assert.Equal(["users.readonly.read"], registry.Permissions.Keys.Where(k => k.StartsWith("users.readonly.", StringComparison.Ordinal)));
        Assert.Empty(registry.Errors);
    }

    [Fact]
    public async Task The_capabilities_option_turns_a_capability_off()
    {
        await using var kit = new UserTestKit(b => b.AddUserStore<FakeUserStore>("customer", t =>
        {
            t.DisplayName = "Customers";
            t.Capabilities = AdminUserCapabilities.Block;
        }));

        Assert.Equal(AdminUserCapabilities.Block, kit.Type("customer").Capabilities);
        Assert.Equal(["users.customer.block", "users.customer.read"], kit.Services.GetRequiredService<AdminPermissionRegistry>().Permissions.Keys.Where(k => k.StartsWith("users.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_permission_description_names_the_type()
    {
        await using var kit = new UserTestKit();
        var text = kit.Services.GetRequiredService<AdminModuleStrings>();

        Assert.Equal("Customers: read the users", text.Description(kit.Services.GetRequiredService<AdminPermissionRegistry>().Find("users.customer.read")!));
        Assert.Equal("Customers: block and unblock", text.Description(kit.Services.GetRequiredService<AdminPermissionRegistry>().Find("users.customer.block")!));
        Assert.Equal("Users", text.ModuleName("users"));
    }

    [Fact]
    public async Task The_types_get_one_menu_group_and_one_link_each_with_the_read_permission()
    {
        await using var kit = new UserTestKit();

        var group = Assert.Single(kit.Services.GetRequiredService<AdminMenu>().Groups, g => g.Title == "MenuUsers");

        Assert.Equal(["users/customer", "users/partner", "users/readonly"], group.Items.Select(i => i.Href));
        Assert.Equal(["users.customer.read", "users.partner.read", "users.readonly.read"], group.Items.Select(i => i.Permission));
        Assert.All(group.Items, i => Assert.Null(i.Page));
        Assert.Equal(["Customers", "Partners", "Read only"], group.Items.Select(i => i.Title));
        Assert.Empty(kit.Services.GetRequiredService<AdminModuleCatalog>().Errors);
    }

    [Fact]
    public async Task The_store_is_a_keyed_scoped_service_and_never_unkeyed()
    {
        await using var kit = new UserTestKit();
        await using var one = kit.Services.CreateAsyncScope();
        await using var two = kit.Services.CreateAsyncScope();

        var customer = one.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>("customer");

        Assert.IsType<FakeUserStore>(customer);
        Assert.Same(customer, one.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>("customer"));
        Assert.NotSame(customer, two.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>("customer"));
        Assert.Null(one.ServiceProvider.GetService<IAdminUserStore>());
        Assert.Null(one.ServiceProvider.GetKeyedService<IAdminUserStore>("Customer"));
    }

    [Fact]
    public async Task Without_a_user_type_the_users_module_records_nothing()
    {
        await using var kit = new UserTestKit(_ => { });
        var users = kit.Services.GetRequiredService<AdminModuleCatalog>().Find("users")!;

        Assert.Empty(users.Permissions);
        Assert.Empty(users.MenuGroups);
        Assert.Empty(users.MenuLinks);
        Assert.Empty(kit.Catalog.Types);
        Assert.Empty(kit.Services.GetRequiredService<AdminPermissionRegistry>().UserTypes);
    }

    [Fact]
    public async Task A_call_after_the_container_is_built_throws()
    {
        var services = new ServiceCollection();
        var builder = services.AddAdminKit(o => o.UsePostgreSql("Host=localhost"));
        await using var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<AdminModuleCatalog>();

        var ex = Assert.Throws<InvalidOperationException>(() => builder.AddUserStore<FakeUserStore>("customer", t => t.DisplayName = "Customers"));
        Assert.Contains("after the service provider was built", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_configure_that_throws_is_wrapped_and_the_arguments_are_required()
    {
        var builder = new ServiceCollection().AddAdminKit(o => o.UsePostgreSql("Host=localhost"));

        var ex = Assert.Throws<InvalidOperationException>(() => builder.AddUserStore<FakeUserStore>("customer", _ => throw new FormatException("bad")));

        Assert.IsType<FormatException>(ex.InnerException);
        Assert.Throws<ArgumentNullException>(() => builder.AddUserStore<FakeUserStore>(null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() => builder.AddUserStore<FakeUserStore>("customer", null!));
    }

    [Fact]
    public async Task A_type_with_a_key_that_breaks_a_rule_records_no_permission_and_fails_the_start_with_every_error()
    {
        await using var kit = new UserTestKit(b => b
            .AddUserStore<FakeUserStore>("Bad-Key", t => t.DisplayName = "Bad")
            .AddUserStore<FakeUserStore>("audit", t => t.DisplayName = "Audit")
            .AddUserStore<FakeUserStore>("customer", t => t.DisplayName = "Customers")
            .AddUserStore<ReadOnlyUserStore>("customer", t => t.DisplayName = string.Empty));

        var registry = kit.Services.GetRequiredService<AdminPermissionRegistry>();
        var ex = Assert.Throws<OptionsValidationException>(() => kit.Services.GetRequiredService<IOptions<AdminKitOptions>>().Value);

        Assert.Equal(["users.customer.block", "users.customer.change_email", "users.customer.edit", "users.customer.read", "users.customer.reset_password"], registry.Permissions.Keys.Where(k => k.StartsWith("users.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Empty(registry.Errors);
        Assert.Contains(ex.Failures, f => f.Contains("User type 'Bad-Key'", StringComparison.Ordinal) && f.Contains("not valid", StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains("'audit' is reserved", StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains("'customer' is already registered", StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains("DisplayName is empty", StringComparison.Ordinal));
        Assert.Equal(["customer"], kit.Catalog.Types.Select(t => t.Key));
    }

    [Fact]
    public async Task V17_a_user_tab_for_one_type_must_name_a_registered_type()
    {
        await using var kit = new UserTestKit(b => b
            .AddModule(new LambdaModule("shop", m => m
                .AddPermission("shop.read", "Read", AdminBuiltInRoles.Admin)
                .AddUserTab<ModuleUserTab>("Orders", "shop.read", userType: "customer")
                .AddUserTab<OrdersTab>("Vendor orders", "shop.read", userType: "vendor")))
            .AddUserStore<FakeUserStore>("customer", t => t.DisplayName = "Customers"));

        var ex = Assert.Throws<OptionsValidationException>(() => kit.Services.GetRequiredService<IOptions<AdminKitOptions>>().Value);

        var error = Assert.Single(ex.Failures);
        Assert.StartsWith("Module 'shop'", error, StringComparison.Ordinal);
        Assert.Contains($"{typeof(OrdersTab).FullName} has the user type 'vendor', which is not registered", error, StringComparison.Ordinal);
    }
}
