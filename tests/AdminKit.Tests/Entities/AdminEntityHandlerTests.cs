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
            e.Field(p => p.Id).Editable();
            e.Field(p => p.Name).Required().Editable();
            e.Field(p => p.Version).Editable();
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
    public async Task With_a_handler_a_field_without_a_setter_stays_display_only_without_editable()
    {
        await using var kit = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopLocked>("locked", e =>
        {
            e.DisplayName = "Locked";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(p => p.Name);
            e.Field(p => p.Name);
            e.UseHandler<LockedHandler>();
        }));

        var errors = kit.StartErrors();

        Assert.Equal(AdminEntityAccess.ReadOnly, kit.Catalog.Find("locked")!.Field("name")!.Access);
        Assert.Contains(errors, m => m.Contains("Update needs at least one field that the form can write. Mark a field without a public setter with Editable()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Editable_needs_a_handler_and_a_member_field()
    {
        await using var noHandler = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopLocked>("locked", e =>
        {
            e.DisplayName = "Locked";
            e.Column(p => p.Name);
            e.Field(p => p.Name).Editable();
        }));
        await using var computed = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopLocked>("locked", e =>
        {
            e.DisplayName = "Locked";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(p => p.Name);
            e.Field(p => p.Name).Editable();
            e.Field("upper", p => p.Name.ToUpperInvariant()).Editable();
            e.UseHandler<LockedHandler>();
        }));

        Assert.Contains(noHandler.StartErrors(), m => m.Contains("the field 'name' has Editable(), which is for a member field of an entity with UseHandler", StringComparison.Ordinal));
        Assert.Contains(computed.StartErrors(), m => m.Contains("the field 'upper' has Editable()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reference_to_a_registered_entity_of_the_same_context_gets_it_as_the_target()
    {
        await using var kit = new EntityTestKit(b => b
            .AddEntity<ShopDbContext, ShopItem>("item", e =>
            {
                e.DisplayName = "Items";
                e.Column(p => p.Name);
            })
            .AddEntity<ShopDbContext, ShopTag>("tag", e =>
            {
                e.DisplayName = "Tags";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(t => t.ShopItemId);
                e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name);
            }));

        Assert.Empty(kit.StartErrors());
        Assert.Same(kit.Catalog.Find("item"), kit.Catalog.Find("tag")!.Field("shop_item_id")!.Reference!.Target);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task E9_a_reference_that_shows_or_searches_a_sensitive_member_of_its_target_stops_the_start(bool search)
    {
        await using var kit = new EntityTestKit(b => b
            .AddEntity<ShopDbContext, ShopItem>("item", e =>
            {
                e.DisplayName = "Items";
                e.Column(p => p.Name);
                e.Sensitive(p => p.Secret);
            })
            .AddEntity<ShopDbContext, ShopTag>("tag", e =>
            {
                e.DisplayName = "Tags";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(t => t.ShopItemId);
                if (search)
                {
                    e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name, search: i => i.Secret);
                }
                else
                {
                    e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name + " " + i.Secret);
                }
            }));

        var error = Assert.Single(kit.StartErrors());

        Assert.Contains("Reference<ShopItem> reads the sensitive member 'secret' of Entity 'item'", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task E9_a_reference_to_an_unregistered_target_is_not_checked_for_sensitive_members()
    {
        await using var kit = Tags(e => e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Secret));

        Assert.Empty(kit.StartErrors());
    }

    [Fact]
    public async Task The_picker_of_a_registered_target_needs_its_read_permission_too()
    {
        await using var kit = new EntityTestKit(b => b
            .AddEntity<ShopDbContext, ShopItem>("item", e =>
            {
                e.DisplayName = "Items";
                e.Column(p => p.Name);
            })
            .AddEntity<ShopDbContext, ShopTag>("tag", e =>
            {
                e.DisplayName = "Tags";
                e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                e.Column(t => t.ShopItemId);
                e.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name);
            }));
        Assert.Empty(kit.StartErrors());
        kit.Authorization.Allowed.UnionWith(["entities.tag.read", "entities.tag.update"]);

        var denied = await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(kit).SearchReferenceAsync(kit.Catalog.Find("tag")!, "shop_item_id", null));

        Assert.Equal("entities.item.read", denied.Permission);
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
        Assert.Equal("(deleted) 7", values.Format(entity, field, new AdminEntityDisplay(7, null), list: false));
        Assert.Equal("(deleted) 1a2b3c4d", values.Format(entity, field, new AdminEntityDisplay("1a2b3c4d-1111-2222-3333-444444444444", null), list: false));
        Assert.Equal("7", values.Format(entity, field, new AdminEntityDisplay(7, null, Hidden: true), list: false));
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
        new AdminEntityExportTickets(TimeProvider.System),
        NullLogger<AdminEntityService>.Instance);
}
