using AdminKit.Entities;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using AdminKit.Tests.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Entities;

/// <summary>An entity with every write operation (no EF model: the access comes from the setters).</summary>
public abstract class EntityWriteContext : ShellTestContext
{
    protected EntityWriteContext()
    {
        var options = new AdminEntityOptions<ShopItem> { DisplayName = "Items" };
        options.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update | AdminEntityOperations.Delete;
        options.Title(p => p.Name);
        options.Column(p => p.Name);
        options.Field(p => p.Name).Required().MaxLength(20);
        options.Field(p => p.Secret);
        options.Field(p => p.Price);
        options.Field("pair", p => new AdminLatLng((double)p.Price, 0));
        Catalog = AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, ShopItem>("item", options)], []);
        Assert.Empty(Catalog.Errors);
        Services.AddSingleton(Catalog);
        Services.AddSingleton<IAdminEntityService>(Service);
        Services.AddSingleton<AdminEntityValues>();
        Services.AddScoped<IAdminAuthorization>(_ => Access);
    }

    internal AdminEntityCatalog Catalog { get; }

    internal FakeEntityService Service { get; } = new();

    internal FakeAuthorization Access { get; } = new();

    internal NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    internal static AdminEntityRecord Lamp() => new("7", "Lamp", ["Lamp", null, 12.5m, new AdminLatLng(12.5, 0)], [], [42u]);
}

public sealed class EntityFormTests : EntityWriteContext
{
    [Fact]
    public void The_edit_form_shows_the_loaded_values_and_the_read_only_field_and_save_waits_for_a_change()
    {
        Service.Record = id => id == "7" ? Lamp() : null;

        var page = Edit("7");

        Assert.Equal("Edit Lamp", page.Find("h1").TextContent.Trim());
        Assert.Equal("Lamp", page.Find(".adminkit-entity-input-name input").GetAttribute("value"));
        Assert.Equal("12.5", page.Find(".adminkit-entity-input-price input").GetAttribute("value"));
        Assert.NotNull(page.Find(".adminkit-entity-input-pair.adminkit-entity-input-readonly"));
        Assert.True(page.Find(".adminkit-form-actions .adminkit-button-primary").HasAttribute("disabled"));
        Assert.Equal("entities/item/details?id=7", page.Find("[data-action='back']").GetAttribute("href"));
    }

    [Fact]
    public async Task The_edit_form_sends_only_the_changed_fields_with_the_version_and_opens_the_detail_page()
    {
        Service.Record = _ => Lamp();
        var page = Edit("7");

        await page.Find(".adminkit-entity-input-price input").InputAsync(new() { Value = "13" });
        await page.Find(".adminkit-entity-reason input").InputAsync(new() { Value = "price list" });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        var write = Assert.Single(Service.Writes);
        Assert.Equal(("update", "7", "price list"), (write.Operation, write.Id, write.Reason));
        Assert.Equal(13m, Assert.Single(write.Values, v => v.Key == "price").Value);
        Assert.Single(write.Values);
        Assert.Equal([42u], write.Version!);
        Assert.EndsWith("/entities/item/details?id=7", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_value_that_does_not_parse_or_breaks_a_rule_shows_on_its_field_and_nothing_is_sent()
    {
        Service.Record = _ => Lamp();
        var page = Edit("7");

        await page.Find(".adminkit-entity-input-price input").InputAsync(new() { Value = "12,5" });
        await page.Find(".adminkit-entity-input-name input").InputAsync(new() { Value = new string('a', 21) });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        Assert.Empty(Service.Writes);
        Assert.Contains("Not a valid value.", page.Find(".adminkit-entity-input-price").TextContent, StringComparison.Ordinal);
        Assert.Contains("Use at most 20 characters.", page.Find(".adminkit-entity-input-name").TextContent, StringComparison.Ordinal);
        Assert.Contains("Correct the marked fields.", page.Find(".adminkit-entity-message").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conflict_offers_a_reload_and_invalid_results_show_on_the_fields_and_on_top()
    {
        Service.Record = _ => Lamp();
        var page = Edit("7");
        await page.Find(".adminkit-entity-input-price input").InputAsync(new() { Value = "13" });

        Service.WriteResult = AdminEntityWriteResult.Conflict();
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        Assert.Contains("Another admin changed this row", page.Find(".adminkit-entity-message").TextContent, StringComparison.Ordinal);
        Assert.NotNull(page.Find("[data-action='reload']"));

        Service.WriteResult = AdminEntityWriteResult.Invalid(new Dictionary<string, string> { ["price"] = "Too cheap.", [""] = "Row rule." });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        Assert.Contains("Too cheap.", page.Find(".adminkit-entity-input-price").TextContent, StringComparison.Ordinal);
        Assert.Contains("Row rule.", page.Find(".adminkit-entity-message").TextContent, StringComparison.Ordinal);

        Service.WriteThrow = new AdminEntityException("item", "update", timedOut: true);
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        Assert.Contains("did not answer in time", page.Find(".adminkit-entity-message").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_new_form_has_the_writable_fields_only_and_sends_them_all()
    {
        var page = Render<EntityNew>(p => p.Add(c => c.Entity, "item"));

        Assert.Equal("New row", page.Find("h1").TextContent.Trim());
        Assert.Empty(page.FindAll(".adminkit-entity-input-pair"));
        await page.Find(".adminkit-entity-input-name input").InputAsync(new() { Value = "Chair" });
        await page.Find(".adminkit-entity-input-price input").InputAsync(new() { Value = "80" });
        Service.WriteResult = AdminEntityWriteResult.Success("9");
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        var write = Assert.Single(Service.Writes);
        Assert.Equal("create", write.Operation);
        Assert.Equal(["name", "secret", "price"], write.Values.Keys);
        Assert.Equal(("Chair", null, 80m), (write.Values["name"], write.Values["secret"], write.Values["price"]));
        Assert.EndsWith("/entities/item/details?id=9", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_create_without_the_key_of_the_new_row_opens_the_list()
    {
        var page = Render<EntityNew>(p => p.Add(c => c.Entity, "item"));
        await page.Find(".adminkit-entity-input-name input").InputAsync(new() { Value = "Chair" });
        await page.Find(".adminkit-entity-input-price input").InputAsync(new() { Value = "80" });
        Service.WriteResult = AdminEntityWriteResult.Success(null);

        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        Assert.EndsWith("/entities/item", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_new_form_shows_a_required_field_error_and_sends_nothing()
    {
        var page = Render<EntityNew>(p => p.Add(c => c.Entity, "item"));

        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        Assert.Empty(Service.Writes);
        Assert.Contains("Enter a value.", page.Find(".adminkit-entity-input-name").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_that_the_scope_does_not_have_shows_not_found_and_no_form()
    {
        var page = Edit("8");

        Assert.Contains("The row was not found.", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-entity-form"));
    }

    private IRenderedComponent<EntityEdit> Edit(string id)
    {
        Navigation.NavigateTo("entities/item/edit?id=" + id);
        return Render<EntityEdit>(p => p.Add(c => c.Entity, "item"));
    }
}

public sealed class EntityDeleteTests : EntityWriteContext
{
    [Fact]
    public void Edit_and_delete_show_only_with_their_permission()
    {
        Service.Record = _ => Lamp();

        var reader = Render("7");
        Assert.Empty(reader.FindAll("[data-action='edit']"));
        Assert.Empty(reader.FindAll("[data-action='delete']"));

        Access.Allowed.UnionWith(["entities.item.update", "entities.item.delete"]);
        var editor = Render("7");

        Assert.Equal("entities/item/edit?id=7", editor.Find("[data-action='edit']").GetAttribute("href"));
        Assert.NotNull(editor.Find("[data-action='delete']"));
    }

    [Fact]
    public async Task A_delete_needs_a_reason_and_then_opens_the_list()
    {
        Service.Record = _ => Lamp();
        Access.Allowed.Add("entities.item.delete");
        var page = Render("7");

        await page.Find("[data-action='delete']").ClickAsync(new());
        await page.Find(".adminkit-entity-delete-form .adminkit-button-danger").ClickAsync(new());
        Assert.Empty(Service.Writes);
        Assert.Contains("Enter a reason.", page.Find(".adminkit-entity-delete-reason").TextContent, StringComparison.Ordinal);

        await page.Find(".adminkit-entity-delete-reason input").InputAsync(new() { Value = "duplicate row" });
        await page.Find(".adminkit-entity-delete-form .adminkit-button-danger").ClickAsync(new());

        var write = Assert.Single(Service.Writes);
        Assert.Equal(("delete", "7", "duplicate row"), (write.Operation, write.Id, write.Reason));
        Assert.EndsWith("/entities/item", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_row_in_use_shows_a_message_and_stays()
    {
        Service.Record = _ => Lamp();
        Service.WriteResult = AdminEntityWriteResult.InUse();
        Access.Allowed.Add("entities.item.delete");
        var page = Render("7");

        await page.Find("[data-action='delete']").ClickAsync(new());
        await page.Find(".adminkit-entity-delete-reason input").InputAsync(new() { Value = "cleanup" });
        await page.Find(".adminkit-entity-delete-form .adminkit-button-danger").ClickAsync(new());

        Assert.Contains("Other rows refer to this row", page.Find(".adminkit-entity-message").TextContent, StringComparison.Ordinal);
        Assert.EndsWith("/entities/item/details?id=7", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void The_list_shows_New_only_with_the_create_permission()
    {
        var reader = Render<EntityList>(p => p.Add(c => c.Entity, "item"));
        Assert.Empty(reader.FindAll("[data-action='new']"));

        Access.Allowed.Add("entities.item.create");
        var creator = Render<EntityList>(p => p.Add(c => c.Entity, "item"));

        Assert.Equal("entities/item/new", creator.Find("[data-action='new']").GetAttribute("href"));
    }

    private IRenderedComponent<EntityDetail> Render(string id)
    {
        Navigation.NavigateTo("entities/item/details?id=" + id);
        return Render<EntityDetail>(p => p.Add(c => c.Entity, "item"));
    }
}
