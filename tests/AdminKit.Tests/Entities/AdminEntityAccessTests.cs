using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.Modules;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Entities;

public sealed class AdminEntityPageAccessTests
{
    private readonly Guid _admin = Guid.NewGuid();
    private readonly EvaluatorKit _kit = new(Registry());

    internal static AdminPermissionRegistry Registry() => AdminPermissionRegistry.Build(
        [
            .. AdminBuiltInModules.Permissions,
            .. EvaluatorKit.TestPermissions,
            new("entities.item.read", "entities", "PermissionEntitiesRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager),
            new("entities.item.update", "entities", "PermissionEntitiesUpdate", AdminBuiltInRoles.Admin),
            new("entities.other.read", "entities", "PermissionEntitiesRead", AdminBuiltInRoles.Admin),
        ],
        [],
        null,
        ["item", "other"]);

    [Theory]
    [InlineData(typeof(EntityList))]
    [InlineData(typeof(EntityDetail))]
    public void The_entity_pages_have_the_per_entity_rule(Type page)
    {
        var rule = _kit.Registry.Pages[page];

        Assert.Equal(AdminPageAccess.Entity, rule.Access);
        Assert.Equal("read", rule.UserTypeVerb);
        Assert.Empty(_kit.Registry.Errors);
    }

    [Fact]
    public async Task Without_route_values_the_check_denies_even_a_SuperAdmin()
    {
        _kit.Store.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);

        Assert.Equal(AdminForbiddenReason.MissingPermission, await _kit.Evaluator.CheckPageAsync(Principals.Admin(_admin, mfa: true), true, typeof(EntityList), CancellationToken.None));
    }

    [Fact]
    public async Task The_check_needs_the_read_permission_of_that_entity()
    {
        _kit.Store.Custom(_admin, "entities.item.read");
        var admin = Principals.Admin(_admin);

        Assert.True((await Check(admin, "item")).IsAllowed);
        Assert.Equal(AdminPageDecision.From(AdminForbiddenReason.MissingPermission), await Check(admin, "other"));
        Assert.Equal(AdminPageDecision.From(AdminForbiddenReason.NotSignedIn), await Check(Principals.Anonymous(), "unknown"));
    }

    [Fact]
    public async Task An_unknown_key_or_another_case_is_not_found()
    {
        _kit.Store.BuiltIn(_admin, AdminBuiltInRoleIds.SuperAdmin);
        var admin = Principals.Admin(_admin, mfa: true);

        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, "Item"));
        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, "unknown"));
        Assert.Equal(AdminPageDecision.NotFound, await Check(admin, 7));

        // A user type route value does not open an entity page.
        Assert.Equal(AdminPageDecision.NotFound, await _kit.Evaluator.CheckPageAsync(admin, true, typeof(EntityList), new Dictionary<string, object?> { ["type"] = "item" }, CancellationToken.None));
    }

    [Fact]
    public void A_page_with_the_per_entity_attribute_outside_AdminKit_or_without_the_route_parameter_breaks_a_rule()
    {
        var errors = new List<string>();

        Assert.Null(AdminPageScanner.Read(typeof(NoEntityRoutePage), _ => null, errors));
        Assert.Contains(errors, e => e.Contains("has no parameter {entity}", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("[AdminEntityPermission]. Only AdminKit's own pages", StringComparison.Ordinal));
    }

    private Task<AdminPageDecision> Check(System.Security.Claims.ClaimsPrincipal user, object key) =>
        _kit.Evaluator.CheckPageAsync(user, false, typeof(EntityList), new Dictionary<string, object?> { ["entity"] = key }, CancellationToken.None);

    [Route("/entities/all")]
    [AdminEntityPermission("read")]
    private sealed class NoEntityRoutePage : ComponentBase;
}

public sealed class AdminEntityServiceTests
{
    [Fact]
    public async Task A_query_that_breaks_a_rule_throws_before_the_permission_check()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name).Search();
            e.Column(p => p.Price).Sort().Filter(AdminFilterKind.Range);
            e.Column(p => p.Status).Filter();
        });
        var service = kit.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminEntityService>();
        var item = kit.Catalog.Find("item")!;

        AdminEntityQuery[] bad =
        [
            new() { PageIndex = -1 },
            new() { PageSize = 101 },
            new() { Search = " " },
            new() { Search = new string('a', 201) },
            new() { SortBy = "name" },
            new() { Filters = new Dictionary<string, AdminEntityFilterValue> { ["name"] = new("x") } },
            new() { Filters = new Dictionary<string, AdminEntityFilterValue> { ["price"] = new(1m) } },
            new() { Filters = new Dictionary<string, AdminEntityFilterValue> { ["price"] = new(null, 1) } },
            new() { Filters = new Dictionary<string, AdminEntityFilterValue> { ["price"] = new(null) } },
            new() { Filters = new Dictionary<string, AdminEntityFilterValue> { ["status"] = new("Active") } },
        ];
        foreach (var query in bad)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(item, query));
        }

        Assert.Empty(kit.Authorization.Checks);
    }

    [Fact]
    public async Task Search_and_find_need_the_read_permission_of_the_entity()
    {
        await using var kit = EntityTestKit.Items(e => e.Column(p => p.Name));
        var service = kit.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminEntityService>();
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.SearchAsync(item, new AdminEntityQuery()));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.FindAsync(item, "1"));
        Assert.Null(await service.FindAsync(item, string.Empty));
        Assert.Equal(["entities.item.read", "entities.item.read"], kit.Authorization.Checks);
    }

    [Fact]
    public async Task Find_with_the_default_sensitive_read_is_rejected_not_unmasked()
    {
        await using var kit = EntityTestKit.Items(e => e.Column(p => p.Name));
        var service = kit.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminEntityService>();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.FindAsync(kit.Catalog.Find("item")!, "1", default(AdminSensitiveRead)));

        Assert.Empty(kit.Authorization.Checks);
    }

    [Fact]
    public async Task Find_with_an_undefined_sensitive_read_throws_before_any_check()
    {
        await using var kit = EntityTestKit.Items(e => e.Column(p => p.Name));
        var service = kit.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminEntityService>();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.FindAsync(kit.Catalog.Find("item")!, "1", (AdminSensitiveRead)7));

        Assert.Empty(kit.Authorization.Checks);
    }

    [Fact]
    public async Task Find_with_never_needs_read_and_does_not_check_update()
    {
        await using var kit = UnreachableItems();
        var service = kit.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminEntityService>();
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.FindAsync(item, "1", AdminSensitiveRead.Never));
        Assert.Equal(["entities.item.read"], kit.Authorization.Checks);

        kit.Authorization.Allowed.UnionWith(["entities.item.read", "entities.item.update"]);
        kit.Authorization.Checks.Clear();
        await Assert.ThrowsAsync<AdminEntityException>(() => service.FindAsync(item, "1", AdminSensitiveRead.Never));
        Assert.Equal(["entities.item.read"], kit.Authorization.Checks);
    }

    [Fact]
    public async Task Find_as_UI_makes_the_checks_of_the_overload_without_the_argument()
    {
        await using var kit = UnreachableItems();
        kit.Authorization.Allowed.UnionWith(["entities.item.read", "entities.item.update"]);
        var service = kit.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminEntityService>();
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<AdminEntityException>(() => service.FindAsync(item, "1", AdminSensitiveRead.AsUi));
        var asUi = kit.Authorization.Checks.ToList();
        kit.Authorization.Checks.Clear();
        await Assert.ThrowsAsync<AdminEntityException>(() => service.FindAsync(item, "1"));

        Assert.Equal(["entities.item.read", "entities.item.update"], asUi);
        Assert.Equal(asUi, kit.Authorization.Checks);
    }

    // No database runs on localhost:1, so a read fails after the permission checks.
    private static EntityTestKit UnreachableItems() => new(
        b =>
        {
            b.Services.AddDbContext<ShopDbContext>(o => Microsoft.EntityFrameworkCore.NpgsqlDbContextOptionsBuilderExtensions.UseNpgsql(o, "Host=localhost;Port=1;Timeout=1"));
            b.AddEntity<ShopDbContext, ShopItem>("item", e =>
            {
                e.DisplayName = "Items";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(p => p.Name);
                e.Column(p => p.Secret).Sensitive();
                e.Field(p => p.Name);
            });
        },
        registerContext: false);

    [Fact]
    public async Task A_failed_database_call_is_an_entity_exception_without_the_value()
    {
        // No database runs on localhost:1, so the read fails.
        await using var kit = new EntityTestKit(
            b =>
            {
                b.Services.AddDbContext<ShopDbContext>(o => Microsoft.EntityFrameworkCore.NpgsqlDbContextOptionsBuilderExtensions.UseNpgsql(o, "Host=localhost;Port=1;Timeout=1"));
                b.AddEntity<ShopDbContext, ShopItem>("item", e => { e.DisplayName = "Items"; e.Column(p => p.Name).Search(); });
            },
            registerContext: false);
        kit.Authorization.Allowed.Add("entities.item.read");
        var service = kit.Services.CreateScope().ServiceProvider.GetRequiredService<IAdminEntityService>();

        var thrown = await Assert.ThrowsAsync<AdminEntityException>(() => service.SearchAsync(kit.Catalog.Find("item")!, new AdminEntityQuery { Search = "secret text" }));

        Assert.False(thrown.TimedOut);
        Assert.Equal(("item", "search"), (thrown.Entity, thrown.Operation));
        Assert.DoesNotContain("secret text", thrown.Message, StringComparison.Ordinal);
    }
}
