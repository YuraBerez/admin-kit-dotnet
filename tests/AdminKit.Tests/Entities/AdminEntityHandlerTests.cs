using AdminKit.Entities;
using AdminKit.Security;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Tests.Entities;

public sealed class LockedHandler : IAdminEntityHandler<ShopLocked>
{
    public Task<AdminEntityResult> CreateAsync(AdminEntityChange<ShopLocked> change, CancellationToken cancellationToken) => Task.FromResult(AdminEntityResult.Success("1"));

    public Task<AdminEntityResult> UpdateAsync(AdminEntityChange<ShopLocked> change, CancellationToken cancellationToken) => Task.FromResult(AdminEntityResult.Success());

    public Task<AdminEntityResult> DeleteAsync(AdminEntityChange<ShopLocked> change, CancellationToken cancellationToken) => Task.FromResult(AdminEntityResult.Rejected("No delete."));
}

/// <summary>The write hook (E8, section 7), the reference field (E5) and the reference picker of the service.</summary>
public sealed class AdminEntityHandlerTests
{
    [Fact]
    public async Task A_handler_is_registered_keyed_and_makes_fields_without_a_setter_writable_without_a_constructor()
    {
        await using var kit = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopLocked>("locked", e =>
        {
            e.DisplayName = "Locked";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
            e.Column(p => p.Name);
            e.Field(p => p.Id);
            e.Field(p => p.Name).Required();
            e.Field(p => p.Version);
            e.UseHandler<LockedHandler>();
        }));

        Assert.Empty(kit.StartErrors());
        var locked = kit.Catalog.Find("locked")!;
        Assert.True(locked.HasHandler);
        Assert.Equal(AdminEntityAccess.Writable, locked.Field("name")!.Access);
        Assert.False(locked.Field("name")!.CanSet);
        Assert.Equal(AdminEntityAccess.ReadOnly, locked.Field("id")!.Access);
        Assert.Equal(AdminEntityAccess.ReadOnly, locked.Field("version")!.Access);
        await using var scope = kit.Services.CreateAsyncScope();
        Assert.IsType<LockedHandler>(scope.ServiceProvider.GetRequiredKeyedService<IAdminEntityHandler<ShopLocked>>("locked"));
    }

    [Fact]
    public async Task E8_a_handler_needs_a_write_operation_and_its_keyed_registration()
    {
        await using var readOnly = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopLocked>("locked", e =>
        {
            e.DisplayName = "Locked";
            e.Column(p => p.Name);
            e.UseHandler<LockedHandler>();
        }));
        await using var removed = new EntityTestKit(b =>
        {
            b.AddEntity<ShopDbContext, ShopLocked>("locked", e =>
            {
                e.DisplayName = "Locked";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(p => p.Name);
                e.Field(p => p.Name);
                e.UseHandler<LockedHandler>();
            });
            var registration = b.Services.Single(d => d.ServiceType == typeof(IAdminEntityHandler<ShopLocked>));
            b.Services.Remove(registration);
        });

        Assert.Contains(readOnly.StartErrors(), m => m.Contains("UseHandler needs Create, Update or Delete", StringComparison.Ordinal));
        Assert.Contains(removed.StartErrors(), m => m.Contains("needs a keyed service IAdminEntityHandler<ShopLocked> with the key 'locked'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_handler_a_field_without_a_setter_stays_read_only_and_create_needs_a_constructor()
    {
        await using var kit = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopLocked>("locked", e =>
        {
            e.DisplayName = "Locked";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create;
            e.Column(p => p.Name);
            e.Field(p => p.Name);
        }));

        var errors = kit.StartErrors();

        Assert.Contains(errors, m => m.Contains("public parameterless constructor", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("Create needs at least one field", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E5_a_reference_is_a_foreign_key_to_its_target_and_a_column_with_the_key_shares_it()
    {
        await using var kit = Tags(e => e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name, search: i => i.Place.City));

        Assert.Empty(kit.StartErrors());
        var tag = kit.Catalog.Find("tag")!;
        var field = tag.Field("shop_item_id")!;
        Assert.NotNull(field.Reference);
        Assert.Equal("Id", field.Reference.PrincipalKey);
        Assert.Same(field.Reference, tag.Column("shop_item_id")!.Reference);
        Assert.Null(tag.Column("text")!.Reference);
    }

    [Fact]
    public async Task E5_a_reference_that_is_not_a_foreign_key_to_the_target_or_is_computed_stops_the_start()
    {
        await using var notForeignKey = Tags(e => e.Field(t => t.Id).Reference<ShopItem>(i => i.Name));
        await using var otherTarget = Tags(e => e.Field(t => t.ShopItemId).Reference<ShopFixed>(f => f.Name));
        await using var notEntity = Tags(e => e.Field(t => t.ShopItemId).Reference<ShopPlace>(p => p.City));
        await using var computed = Tags(e => e.Field("item", t => t.ShopItemId).Reference<ShopItem>(i => i.Name));

        Assert.Contains(notForeignKey.StartErrors(), m => m.Contains("the field 'id' is not a foreign key of the entity to ShopItem", StringComparison.Ordinal));
        Assert.Contains(otherTarget.StartErrors(), m => m.Contains("the field 'shop_item_id' is not a foreign key of the entity to ShopFixed", StringComparison.Ordinal));
        Assert.Contains(notEntity.StartErrors(), m => m.Contains("needs an entity type of the context", StringComparison.Ordinal));
        Assert.Contains(computed.StartErrors(), m => m.Contains("Reference needs a foreign key member", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_picker_needs_read_and_create_or_update_and_a_writable_reference_field()
    {
        await using var kit = Tags(e => e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name), AdminEntityOperations.Read | AdminEntityOperations.Update);
        Assert.Empty(kit.StartErrors());
        var service = Service(kit);
        var tag = kit.Catalog.Find("tag")!;

        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchReferenceAsync(tag, "text", null));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchReferenceAsync(tag, "shop_item_id", new string('x', 201)));
        Assert.Empty(kit.Authorization.Checks);

        kit.Authorization.Allowed.Add("entities.tag.read");
        var denied = await Assert.ThrowsAsync<AdminForbiddenException>(() => service.SearchReferenceAsync(tag, "shop_item_id", "lamp"));
        Assert.Equal("entities.tag.update", denied.Permission);
        Assert.Equal(["entities.tag.read", "entities.tag.update", "entities.tag.update"], kit.Authorization.Checks);
    }

    [Fact]
    public async Task A_reference_value_shows_its_text_or_its_key_and_the_form_text_is_the_key()
    {
        await using var kit = Tags(e => e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name));
        var entity = kit.Catalog.Find("tag")!;
        var field = entity.Field("shop_item_id")!;
        var values = kit.Services.GetRequiredService<AdminEntityValues>();

        Assert.Equal("Desk lamp", values.Format(entity, field, new AdminEntityDisplay(7, "Desk lamp"), list: true));
        Assert.Equal("7", values.Format(entity, field, new AdminEntityDisplay(7, null), list: false));
        Assert.Equal(new string('a', 200) + "…", values.Format(entity, field, new AdminEntityDisplay(7, new string('a', 300)), list: true));
        Assert.Equal("7", AdminEntityValues.ToText(field, new AdminEntityDisplay(7, "Desk lamp")));
    }

    private static EntityTestKit Tags(Action<AdminEntityOptions<ShopTag>> configure, AdminEntityOperations operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update) =>
        new(b => b.AddEntity<ShopDbContext, ShopTag>("tag", e =>
        {
            e.DisplayName = "Tags";
            e.Operations = operations;
            e.Column(t => t.Text);
            e.Column(t => t.ShopItemId);
            e.Field(t => t.Text);
            configure(e);
        }));

    private static AdminEntityService Service(EntityTestKit kit) => new(
        kit.Authorization,
        new FakeUnitOfWork(),
        kit.Services.GetRequiredService<AdminEntityValues>(),
        new AdminContext(new AdminAuthenticationState()),
        kit.Services.GetRequiredService<IServiceScopeFactory>(),
        TimeProvider.System,
        NullLogger<AdminEntityService>.Instance);
}
