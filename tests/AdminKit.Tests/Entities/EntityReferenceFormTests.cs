using AdminKit.Components;
using AdminKit.Entities;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using AdminKit.Tests.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Entities;

/// <summary>The reference picker and the lat/lng pair inputs of the form (no EF model: a fake service).</summary>
public sealed class EntityReferenceFormTests : ShellTestContext
{
    public EntityReferenceFormTests()
    {
        var options = new AdminEntityOptions<ShopTag> { DisplayName = "Tags" };
        options.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
        options.Title(t => t.Text);
        options.Column(t => t.Text);
        options.Field(t => t.Text);
        options.Field(t => t.ShopItemId).Reference<ShopItem>(i => i.Name);
        options.Field("spot", t => t.Id == 0 ? (AdminLatLng?)null : new AdminLatLng(t.Id, t.ShopItemId), (_, _) => { });
        Catalog = AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, ShopTag>("tag", options)], []);
        Assert.Empty(Catalog.Errors);
        Services.AddSingleton(Catalog);
        Services.AddSingleton<IAdminEntityService>(Service);
        Services.AddSingleton<AdminEntityValues>();
        Services.AddScoped<IAdminAuthorization>(_ => new FakeAuthorization());
    }

    internal AdminEntityCatalog Catalog { get; }

    internal FakeEntityService Service { get; } = new();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private static AdminEntityRecord Tag() => new("3", "red", ["red", new AdminEntityDisplay(7, "Desk lamp"), new AdminLatLng(48.137154, 11.576124)], [], null);

    [Fact]
    public async Task The_picker_shows_the_display_text_of_the_loaded_row_searches_and_sends_the_key_of_the_choice()
    {
        Service.Record = _ => Tag();
        Service.Options = text => text == "cha" ? [new AdminPickerItem("9", "Chair")] : [new AdminPickerItem("7", "Desk lamp"), new AdminPickerItem("9", "Chair")];
        Navigation.NavigateTo("entities/tag/edit?id=3");
        var page = Render<EntityEdit>(p => p.Add(c => c.Entity, "tag"));

        Assert.Equal("Desk lamp", page.Find("input.adminkit-picker-input").GetAttribute("value"));
        var picker = page.FindComponent<AdminEntityPicker>();

        // The text of the chosen row is no search; typed text is.
        var first = await picker.Instance.Search(new AdminPickerRequest { Text = null }, CancellationToken.None);
        var found = await picker.Instance.Search(new AdminPickerRequest { Text = "cha" }, CancellationToken.None);
        Assert.Equal(2, first.Items.Count);
        Assert.Equal([("shop_item_id", null), ("shop_item_id", "cha")], Service.ReferenceSearches);
        await page.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(Assert.Single(found.Items).Id));
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        var write = Assert.Single(Service.Writes);
        Assert.Equal(9, write.Values["shop_item_id"]);
        Assert.Single(write.Values);
    }

    [Fact]
    public async Task The_pair_has_two_number_inputs_and_sends_one_value_or_shows_an_error_for_one_half()
    {
        Service.Record = _ => Tag();
        Navigation.NavigateTo("entities/tag/edit?id=3");
        var page = Render<EntityEdit>(p => p.Add(c => c.Entity, "tag"));

        Assert.Equal("48.137154", page.Find(".adminkit-entity-lat input").GetAttribute("value"));
        Assert.Equal("11.576124", page.Find(".adminkit-entity-lng input").GetAttribute("value"));
        Assert.Equal("number", page.Find(".adminkit-entity-lat input").GetAttribute("type"));
        Assert.Contains("Spot: latitude", page.Find(".adminkit-entity-lat").TextContent, StringComparison.Ordinal);

        await page.Find(".adminkit-entity-lng input").InputAsync(new() { Value = string.Empty });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        Assert.Empty(Service.Writes);
        Assert.Contains("Not a valid value.", page.Find(".adminkit-entity-pair").TextContent, StringComparison.Ordinal);

        await page.Find(".adminkit-entity-lat input").InputAsync(new() { Value = "-33.5" });
        await page.Find(".adminkit-entity-lng input").InputAsync(new() { Value = "151.25" });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        Assert.Equal(new AdminLatLng(-33.5, 151.25), Assert.Single(Service.Writes).Values["spot"]);
    }

    [Fact]
    public async Task Clearing_both_halves_sends_null_and_a_value_out_of_range_is_invalid()
    {
        Service.Record = _ => Tag();
        Navigation.NavigateTo("entities/tag/edit?id=3");
        var page = Render<EntityEdit>(p => p.Add(c => c.Entity, "tag"));

        await page.Find(".adminkit-entity-lat input").InputAsync(new() { Value = "91" });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        Assert.Empty(Service.Writes);

        await page.Find(".adminkit-entity-lat input").InputAsync(new() { Value = string.Empty });
        await page.Find(".adminkit-entity-lng input").InputAsync(new() { Value = string.Empty });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        var write = Assert.Single(Service.Writes);
        Assert.Null(write.Values["spot"]);
    }

    [Fact]
    public async Task A_rejected_write_shows_the_message()
    {
        Service.Record = _ => Tag();
        Navigation.NavigateTo("entities/tag/edit?id=3");
        var page = Render<EntityEdit>(p => p.Add(c => c.Entity, "tag"));
        await page.Find(".adminkit-entity-input-text input").InputAsync(new() { Value = "blue" });

        Service.WriteResult = AdminEntityWriteResult.Rejected("The tag list is closed.");
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());
        Assert.Contains("The tag list is closed.", page.Find(".adminkit-entity-message").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("[data-action='reload']"));
    }
}
