using AdminKit.Modules;

namespace AdminKit.Tests.Modules;

/// <summary>Actions in the module builder and the catalog: the start checks V13 to V15 and V17 for actions, and the order.</summary>
public sealed class AdminModuleActionTests
{
    [Fact]
    public void Valid_actions_give_no_error_and_are_in_the_catalog_in_order()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b
            .AddAction(ActionKit.Action("shop.block", order: 2))
            .AddAction(ActionKit.Action("shop.users.unblock", scope: AdminActionScope.RowAndBulk, userType: "customer"))
            .AddAction(ActionKit.Action("shop.a.b.c", scope: AdminActionScope.Bulk, title: "A"))));

        Assert.Empty(catalog.Errors);
        Assert.Equal(["shop.a.b.c", "shop.users.unblock", "shop.block"], catalog.Actions.Select(a => a.Action.Id));
        Assert.Same(catalog.Actions[1], catalog.FindAction("shop.users.unblock"));
        Assert.Equal("customer", catalog.Actions[1].Action.UserType);
        Assert.Null(catalog.FindAction("shop.unknown"));
    }

    [Fact]
    public void Equal_order_and_title_sort_by_module_order()
    {
        var catalog = ModuleKit.Build(
            new LambdaModule("stock", b => b.AddPermission("stock.read", "Read", AdminBuiltInRoles.None).AddAction(ActionKit.Action("stock.go", "stock.read", title: "Go"))),
            ModuleKit.Shop(b => b.AddAction(ActionKit.Action("shop.go", title: "Go"))));

        Assert.Equal(["stock.go", "shop.go"], catalog.Actions.Select(a => a.Action.Id));
    }

    [Fact]
    public void An_action_may_use_a_permission_of_another_module()
    {
        Assert.Empty(ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action("shop.block", "roles.manage")))).Errors);
    }

    [Theory]
    [InlineData("shop")]
    [InlineData("shop.")]
    [InlineData("shop.Block")]
    [InlineData("shop.a.b.c.d")]
    [InlineData("shop.block-user")]
    [InlineData("")]
    public void V13_an_action_ID_that_breaks_the_rule(string id)
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action(id))));

        AssertError(catalog, $"Module 'shop' ({typeof(LambdaModule).FullName}): the action '{id}' has an ID that is not valid.");
        Assert.Empty(catalog.Actions);
    }

    [Fact]
    public void V13_an_action_ID_longer_than_100_characters()
    {
        var id = "shop." + new string('a', 96);

        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action(id)))), "has an ID that is not valid");
        Assert.Empty(ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action(id[..100])))).Errors);
    }

    [Fact]
    public void V13_an_action_ID_of_another_module()
    {
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action("roles.block")))), "the action 'roles.block' does not start with the module ID. Use 'shop.<verb>'.");
    }

    [Fact]
    public void V13_a_duplicate_action_ID()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action("shop.block")).AddAction(ActionKit.Action("shop.block", title: "Again"))));

        AssertError(catalog, $"the action 'shop.block' is already registered by Module 'shop' ({typeof(LambdaModule).FullName}).");
        Assert.Single(catalog.Actions);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void V13_an_empty_title(string title)
    {
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action("shop.block", title: title)))), "the action 'shop.block' has no title.");
    }

    [Fact]
    public void V13_null_members_are_start_errors_not_exceptions()
    {
        var action = new AdminActionDefinition<AdminUserRef> { Id = null!, Title = null!, Permission = null!, RunAsync = null! };

        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(action)));

        AssertError(catalog, "the action '' has an ID that is not valid.");
        AssertError(catalog, "the action '' has no title.");
        AssertError(catalog, "the action '' has no RunAsync.");
        AssertError(catalog, "the action '' needs the permission '', which is not registered.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(7)]
    public void V13_a_scope_without_row_or_bulk(int scope)
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action("shop.block", scope: (AdminActionScope)scope))));

        AssertError(catalog, $"the action 'shop.block' has the scope '{(AdminActionScope)scope}', which is not valid.");
    }

    [Fact]
    public void V14_a_target_type_other_than_AdminUserRef_or_AdminEntityRef()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(new AdminActionDefinition<string>
        {
            Id = "shop.ship",
            Title = "Ship",
            Permission = "shop.read",
            RunAsync = (_, _) => Task.FromResult(AdminActionResult.Success()),
        })));

        AssertError(catalog, $"the action 'shop.ship' has the target type {typeof(string).FullName}. Actions are on {typeof(AdminUserRef).FullName} or {typeof(AdminEntityRef).FullName}.");
        Assert.Empty(catalog.Actions);
    }

    [Fact]
    public void V14_an_entity_action_needs_an_entity_key_and_no_user_type_and_a_user_action_no_entity_key()
    {
        var catalog = ModuleKit.Build(ModuleKit.Shop(b => b
            .AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "shop.ship", Title = "Ship", Permission = "shop.read", RunAsync = (_, _) => Task.FromResult(AdminActionResult.Success()) })
            .AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "shop.pack", Title = "Pack", Permission = "shop.read", EntityKey = "order", UserType = "customer", RunAsync = (_, _) => Task.FromResult(AdminActionResult.Success()) })
            .AddAction(new AdminActionDefinition<AdminUserRef> { Id = "shop.call", Title = "Call", Permission = "shop.read", EntityKey = "order", RunAsync = (_, _) => Task.FromResult(AdminActionResult.Success()) })
            .AddAction(new AdminActionDefinition<AdminEntityRef> { Id = "shop.label", Title = "Label", Permission = "shop.read", EntityKey = "order", RunAsync = (_, _) => Task.FromResult(AdminActionResult.Success()) })));

        AssertError(catalog, "the action 'shop.ship' is an action on entity rows and needs the key of a registered entity in EntityKey");
        AssertError(catalog, "the action 'shop.pack' is an action on entity rows and has the user type 'customer'. Use null.");
        AssertError(catalog, "the action 'shop.call' is an action on app users and has the entity key 'order'. Use null.");
        var valid = Assert.Single(catalog.Actions);
        Assert.Equal(("shop.label", "order"), (valid.Action.Id, valid.Action.EntityKey));
        Assert.True(valid.Fits(new AdminEntityRef("order", "1")));
        Assert.False(valid.Fits(new AdminEntityRef("invoice", "1")));
        Assert.False(valid.Fits(new AdminUserRef("customer", "1")));
    }

    [Fact]
    public void V15_an_action_permission_that_is_not_registered()
    {
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action("shop.block", "shop.unknown")))), "the action 'shop.block' needs the permission 'shop.unknown', which is not registered.");
    }

    [Theory]
    [InlineData("Customer")]
    [InlineData("1x")]
    [InlineData("")]
    public void V17_an_action_user_type_that_breaks_the_rule(string userType)
    {
        AssertError(ModuleKit.Build(ModuleKit.Shop(b => b.AddAction(ActionKit.Action("shop.block", userType: userType)))), $"the action 'shop.block' has the user type '{userType}', which is not valid.");
    }

    [Fact]
    public void AddAction_with_null_throws_and_after_Configure_throws()
    {
        var module = ModuleKit.Shop(b => Assert.Throws<ArgumentNullException>(() => b.AddAction<AdminUserRef>(null!)));
        ModuleKit.Build(module);

        Assert.Throws<InvalidOperationException>(() => module.Builder!.AddAction(ActionKit.Action("shop.late")));
    }

    private static void AssertError(AdminModuleCatalog catalog, string text) =>
        Assert.True(catalog.Errors.Any(e => e.Contains(text, StringComparison.Ordinal)), $"Expected an error with: {text}\nErrors:\n{string.Join('\n', catalog.Errors)}");
}

/// <summary>Action definitions for the tests.</summary>
internal static class ActionKit
{
    public static AdminActionDefinition<AdminUserRef> Action(
        string id,
        string permission = "shop.read",
        AdminActionScope scope = AdminActionScope.Row,
        string? userType = null,
        string title = "Block",
        int order = 0,
        bool requiresReason = false,
        bool requiresConfirmation = false,
        Func<AdminActionContext<AdminUserRef>, CancellationToken, Task<AdminActionResult>>? run = null) => new()
        {
            Id = id,
            Title = title,
            Permission = permission,
            Scope = scope,
            UserType = userType,
            Order = order,
            RequiresReason = requiresReason,
            RequiresConfirmation = requiresConfirmation,
            RunAsync = run ?? ((_, _) => Task.FromResult(AdminActionResult.Success())),
        };
}
