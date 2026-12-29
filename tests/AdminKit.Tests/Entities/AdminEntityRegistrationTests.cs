using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.Modules;
using AdminKit.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Entities;

public sealed class AdminEntityRegistrationTests
{
    [Fact]
    public async Task Read_only_is_the_default_and_records_one_permission_a_menu_group_and_a_link()
    {
        await using var kit = EntityTestKit.Items(e => e.Column(p => p.Name));

        var registry = kit.Services.GetRequiredService<AdminPermissionRegistry>();
        var read = registry.Find("entities.item.read")!;
        var module = kit.Services.GetRequiredService<AdminModuleCatalog>().Find("entities")!;

        Assert.Empty(kit.StartErrors());
        Assert.Equal(AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager, read.GrantTo);
        Assert.False(read.Sensitive);
        Assert.Equal("Items", read.DescriptionArgument);
        Assert.Null(registry.Find("entities.item.update"));
        Assert.Equal(["item"], registry.Entities);
        var group = Assert.Single(module.MenuGroups);
        Assert.Equal(("entities", "MenuEntities"), (group.Id, group.Title));
        var link = Assert.Single(module.MenuLinks);
        Assert.Equal(("entities/item", "Items", "entities", "entities.item.read"), (link.Href, link.Title, link.Group, link.Permission));
        Assert.Contains(kit.Services.GetRequiredService<AdminMenu>().Groups, g => g.Title == "MenuEntities" && g.Items.Any(i => i.Href == "entities/item"));
    }

    [Fact]
    public async Task Every_enabled_operation_has_its_permission_export_is_sensitive_and_Permission_changes_the_defaults()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update | AdminEntityOperations.Delete | AdminEntityOperations.Export;
            e.Column(p => p.Name);
            e.Field(p => p.Name);
            e.Permission(AdminEntityOperations.Delete, AdminBuiltInRoles.Admin, sensitive: true);
        });

        var registry = kit.Services.GetRequiredService<AdminPermissionRegistry>();

        Assert.Empty(kit.StartErrors());
        Assert.Equal(AdminBuiltInRoles.Admin, registry.Find("entities.item.create")!.GrantTo);
        Assert.False(registry.Find("entities.item.update")!.Sensitive);
        Assert.True(registry.Find("entities.item.delete")!.Sensitive);
        Assert.True(registry.Find("entities.item.export")!.Sensitive);
    }

    [Fact]
    public async Task A_menu_group_of_a_module_holds_the_link_and_the_group_Data_is_not_added()
    {
        await using var kit = new EntityTestKit(b => b
            .AddModule(new Modules.LambdaModule("shop", m => m.AddMenuGroup("shop", "Shop")))
            .AddEntity<ShopDbContext, ShopItem>("item", e =>
            {
                e.DisplayName = "Items";
                e.MenuGroup = "shop";
                e.Column(p => p.Name);
            }));

        var module = kit.Services.GetRequiredService<AdminModuleCatalog>().Find("entities")!;

        Assert.Empty(kit.StartErrors());
        Assert.Empty(module.MenuGroups);
        Assert.Equal("shop", Assert.Single(module.MenuLinks).Group);
    }

    [Fact]
    public async Task A_key_that_is_not_valid_or_used_twice_adds_no_definition_and_stops_the_start()
    {
        await using var kit = new EntityTestKit(b => b
            .AddEntity<ShopDbContext, ShopItem>("Item", e => { e.DisplayName = "A"; e.Column(p => p.Name); })
            .AddEntity<ShopDbContext, ShopItem>("item", e => { e.DisplayName = "B"; e.Column(p => p.Name); })
            .AddEntity<ShopDbContext, ShopItem>("item", e => { e.DisplayName = "C"; e.Column(p => p.Name); }));

        var errors = kit.StartErrors();

        Assert.Contains(errors, e => e.Contains("Entity 'Item'", StringComparison.Ordinal) && e.Contains("not valid", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("'item' is already registered", StringComparison.Ordinal));
        Assert.Single(kit.Services.GetRequiredService<AdminModuleCatalog>().Find("entities")!.MenuLinks);
        Assert.Equal("B", Assert.Single(kit.Catalog.Entities).DisplayName);
    }

    [Fact]
    public void A_configure_exception_is_wrapped_and_a_call_after_the_build_throws()
    {
        var services = new ServiceCollection();
        var builder = services.AddAdminKit(o => o.UsePostgreSql("Host=localhost"));

        var thrown = Assert.Throws<InvalidOperationException>(() => builder.AddEntity<ShopDbContext, ShopItem>("item", _ => throw new FormatException("x")));
        Assert.IsType<FormatException>(thrown.InnerException);

        using var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<AdminModuleCatalog>();
        Assert.Throws<InvalidOperationException>(() => builder.AddEntity<ShopDbContext, ShopItem>("late", e => e.DisplayName = "Late"));
    }

    [Fact]
    public void Member_keys_are_the_snake_case_path_and_labels_are_in_sentence_case()
    {
        var options = new AdminEntityOptions<ShopItem>();

        var city = options.Column(p => p.Place.City);
        var updated = options.Column(p => p.UpdatedAt);
        var computed = options.Field("price_with_tax", p => p.Price * 1.2m);

        Assert.Equal("place_city", city.Key);
        Assert.Equal("updated_at", updated.Key);
        Assert.Equal("price_with_tax", computed.Key);
        Assert.Equal(["City", "Updated at"], options.Columns.Select(c => c.Label));
        Assert.Equal("Price with tax", options.Fields[0].Label);
        Assert.True(options.Fields[0].IsComputed);
        Assert.Equal("html_text", AdminEntityExpressions.SnakeCase("HTMLText"));
        Assert.Equal("item2_count", AdminEntityExpressions.SnakeCase("Item2Count"));
    }

    [Fact]
    public void An_expression_that_is_not_a_member_chain_is_an_error_of_the_call()
    {
        var options = new AdminEntityOptions<ShopItem>();

        options.Column(p => p.Name.ToUpperInvariant());
        options.Sensitive(p => p.Price * 2);
        options.Children(p => p.Tags.Where(t => t.Id > 0), c => c.Column(t => t.Text));

        Assert.Equal(3, options.Errors.Count);
    }
}
