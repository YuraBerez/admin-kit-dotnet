using AdminKit.Components;
using AdminKit.Entities;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using AdminKit.Tests.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Tests.Entities;

public sealed class GearRow
{
    public int Id { get; set; }

    public string? Sku { get; set; }

    public ShopStatus Kind { get; set; }

    public bool Active { get; set; }

    public int? Size { get; set; }

    public ShopStatus Stage { get; set; }
}

/// <summary>The select field and the status-chip column on the list, the detail page and the form.</summary>
public sealed class EntitySelectPageTests : ShellTestContext
{
    public EntitySelectPageTests()
    {
        var gear = new AdminEntityOptions<GearRow> { DisplayName = "Gear" };
        gear.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
        gear.Title(g => g.Sku);
        gear.Column(g => g.Id);
        gear.Column(g => g.Sku).Filter();
        gear.Column(g => g.Kind).Filter().Chip(ShopStatus.Active, AdminStatusTone.Success, "Live").ChipDefault(AdminStatusTone.Warning);
        gear.Column(g => g.Active).Filter().Chip(true, AdminStatusTone.Success, "On").ChipDefault(AdminStatusTone.Error);
        gear.Column(g => g.Stage).Filter().Chip(ShopStatus.Active, AdminStatusTone.Success, "Running");
        gear.Field(g => g.Sku).Options(SkusAsync).NoneOption("No SKU");
        gear.Field(g => g.Kind).Option(ShopStatus.Draft, "Draft").Option(ShopStatus.Active, "Live");
        gear.Field(g => g.Size).Option(1, "Small").Option(2, "Large");
        Catalog = AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, GearRow>("gear", gear)], []);
        Assert.Empty(Catalog.Errors);
        Services.AddSingleton(Catalog);
        Services.AddSingleton<IAdminEntityService>(Service);
        Services.AddSingleton<AdminEntityValues>();
        Services.AddScoped<IAdminAuthorization>(_ => Access);
    }

    internal AdminEntityCatalog Catalog { get; }

    internal FakeEntityService Service { get; } = new();

    internal FakeAuthorization Access { get; } = new();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    // Completes at once, so each page renders with the options (the service tests cover a source that yields).
    private static async Task<IEnumerable<AdminEntityOption<string?>>> SkusAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        return [new("L-1", "Lamp"), new("L-2", "Desk")];
    }

    private static AdminEntityRow Row(string id, string? sku, ShopStatus kind, bool active) => new(id, [int.Parse(id, System.Globalization.CultureInfo.InvariantCulture), sku, kind, active, kind]);

    private IRenderedComponent<EntityList> List()
    {
        Render<MudPopoverProvider>();
        return Render<EntityList>(p => p.Add(c => c.Entity, "gear"));
    }

    [Fact]
    public void The_list_shows_chips_with_their_tone_and_label_and_the_option_label_of_a_select_column()
    {
        Service.Page = _ => new AdminEntityPage([Row("1", "L-1", ShopStatus.Active, true), Row("2", "L-9", ShopStatus.Draft, false), Row("3", null, ShopStatus.Draft, true)], 3, false);

        var page = List();

        var rows = page.FindAll("tr.adminkit-entity-row");
        Assert.Equal(["1", "Lamp", "Live", "On", "Running"], rows[0].QuerySelectorAll("td").Select(td => td.TextContent.Trim()));
        Assert.Equal(["2", "L-9", "Draft", "No", "Draft"], rows[1].QuerySelectorAll("td").Select(td => td.TextContent.Trim()));
        Assert.Equal("—", rows[2].QuerySelector("td[data-column=sku]")!.TextContent.Trim());
        Assert.Contains("adminkit-status-success", rows[0].QuerySelector("td[data-column=kind] .adminkit-entity-chip .adminkit-status-chip")!.ClassName, StringComparison.Ordinal);
        Assert.Contains("adminkit-status-warning", rows[1].QuerySelector("td[data-column=kind] .adminkit-status-chip")!.ClassName, StringComparison.Ordinal);
        Assert.Contains("adminkit-status-error", rows[1].QuerySelector("td[data-column=active] .adminkit-status-chip")!.ClassName, StringComparison.Ordinal);
        Assert.Null(rows[0].QuerySelector("td[data-column=sku] .adminkit-status-chip"));
    }

    [Fact]
    public async Task The_filters_of_a_select_column_and_a_chip_column_are_selects_of_their_values()
    {
        var page = List();

        var filters = page.FindComponents<AdminSelect<string>>().ToDictionary(s => s.Instance.AdditionalAttributes!["data-filter"].ToString()!, s => s);
        Assert.Equal(["Lamp", "Desk"], filters["sku"].Instance.Options.Skip(1).Select(o => o.Text));
        Assert.Equal([string.Empty, "L-1", "L-2"], filters["sku"].Instance.Options.Select(o => o.Value));
        // The kind column shares the options of the kind field; a chip column without a select field offers its mapped values.
        Assert.Equal(["Draft", "Live"], filters["kind"].Instance.Options.Skip(1).Select(o => o.Text));
        // A chip column of a Boolean or an enum offers every value: the chip label where it is mapped, else the usual text.
        Assert.Equal(["true", "false"], filters["active"].Instance.Options.Skip(1).Select(o => o.Value));
        Assert.Equal(["On", "No"], filters["active"].Instance.Options.Skip(1).Select(o => o.Text));
        Assert.Equal([("Draft", "Draft"), ("Active", "Running")], filters["stage"].Instance.Options.Skip(1).Select(o => (o.Value, o.Text)));

        await page.InvokeAsync(() => filters["sku"].Instance.ValueChanged.InvokeAsync("L-2"));
        Assert.Equal("L-2", Service.Queries[^1].Filters["sku"].Value);
        Assert.DoesNotContain("L-2", Navigation.Uri, StringComparison.Ordinal);

        await page.InvokeAsync(() => filters["kind"].Instance.ValueChanged.InvokeAsync("Active"));
        Assert.Contains("f.kind=Active", Navigation.Uri, StringComparison.Ordinal);
        Assert.Equal(ShopStatus.Active, Service.Queries[^1].Filters["kind"].Value);

        // An unmapped value still filters.
        await page.InvokeAsync(() => filters["stage"].Instance.ValueChanged.InvokeAsync("Draft"));
        Assert.Equal(ShopStatus.Draft, Service.Queries[^1].Filters["stage"].Value);
        await page.InvokeAsync(() => filters["active"].Instance.ValueChanged.InvokeAsync("false"));
        Assert.Equal(false, Service.Queries[^1].Filters["active"].Value);
    }

    [Fact]
    public void A_failed_option_load_keeps_the_list_with_the_raw_values()
    {
        Service.ChoicesThrow = new AdminEntityException("gear", "options", timedOut: false);
        Service.Page = _ => new AdminEntityPage([Row("1", "L-1", ShopStatus.Active, true)], 1, false);

        var page = List();

        Assert.Equal("L-1", page.Find("tr.adminkit-entity-row td[data-column=sku]").TextContent.Trim());
        Assert.Equal("Live", page.Find("tr.adminkit-entity-row td[data-column=kind]").TextContent.Trim());

        // A select column whose options did not load gets the filter of its kind: a text box, or the enum select.
        var selectFilters = page.FindComponents<AdminSelect<string>>().Select(f => f.Instance.AdditionalAttributes!["data-filter"].ToString()).ToList();
        Assert.Equal(["active", "stage"], selectFilters);
        Assert.Contains(page.FindComponents<MudSelect<string>>(), s => s.Instance.Class?.Contains("adminkit-entity-filter", StringComparison.Ordinal) == true && s.Instance.UserAttributes["data-filter"]?.ToString() == "kind");
        Assert.NotEmpty(page.FindAll("[data-filter=sku]"));
    }

    [Fact]
    public void The_detail_page_shows_the_option_label_and_the_chip_of_the_column_with_the_same_key()
    {
        Service.Record = _ => new AdminEntityRecord("1", "L-1", ["L-1", ShopStatus.Active, 2], [], null);
        Navigation.NavigateTo("entities/gear/details?id=1");

        var page = Render<EntityDetail>(p => p.Add(c => c.Entity, "gear"));

        Assert.Equal("Lamp", page.Find("tr[data-field=sku] td").TextContent.Trim());
        Assert.Equal("Live", page.Find("tr[data-field=kind] td").TextContent.Trim());
        Assert.Contains("adminkit-status-success", page.Find("tr[data-field=kind] .adminkit-status-chip").ClassName, StringComparison.Ordinal);
        Assert.Equal("Large", page.Find("tr[data-field=size] td").TextContent.Trim());
    }

    [Fact]
    public async Task The_new_form_has_selects_with_the_none_option_and_sends_typed_values()
    {
        Render<MudPopoverProvider>();
        var page = Render<EntityNew>(p => p.Add(c => c.Entity, "gear"));

        var selects = page.FindComponents<AdminSelect<string>>().ToDictionary(s => s.Instance.AdditionalAttributes!["data-field"].ToString()!, s => s);
        Assert.Equal([(string.Empty, "No SKU"), ("L-1", "Lamp"), ("L-2", "Desk")], selects["sku"].Instance.Options.Select(o => (o.Value, o.Text)));
        Assert.Equal([(string.Empty, "—"), ("Draft", "Draft"), ("Active", "Live")], selects["kind"].Instance.Options.Select(o => (o.Value, o.Text)));
        Assert.Equal([(string.Empty, "—"), ("1", "Small"), ("2", "Large")], selects["size"].Instance.Options.Select(o => (o.Value, o.Text)));
        Assert.True(selects["kind"].Instance.Required);
        Assert.False(selects["size"].Instance.Required);

        await page.InvokeAsync(() => selects["sku"].Instance.ValueChanged.InvokeAsync("L-2"));
        await page.InvokeAsync(() => selects["kind"].Instance.ValueChanged.InvokeAsync("Active"));
        await page.InvokeAsync(() => selects["size"].Instance.ValueChanged.InvokeAsync("2"));
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        var write = Assert.Single(Service.Writes);
        Assert.Equal("L-2", write.Values["sku"]);
        Assert.Equal(ShopStatus.Active, write.Values["kind"]);
        Assert.Equal(2, write.Values["size"]);
    }

    [Fact]
    public async Task The_edit_form_keeps_a_stored_value_that_is_no_option_and_shows_the_server_check_on_the_field()
    {
        Service.Record = _ => new AdminEntityRecord("1", "L-9", ["L-9", ShopStatus.Active, null], [], null);
        Navigation.NavigateTo("entities/gear/edit?id=1");
        Render<MudPopoverProvider>();
        var page = Render<EntityEdit>(p => p.Add(c => c.Entity, "gear"));
        var selects = page.FindComponents<AdminSelect<string>>().ToDictionary(s => s.Instance.AdditionalAttributes!["data-field"].ToString()!, s => s);

        Assert.Equal("L-9", selects["sku"].Instance.Value);
        Assert.Contains(("L-9", "L-9"), selects["sku"].Instance.Options.Select(o => (o.Value, o.Text)));

        // The select shows the label of the chosen option, not the stored value.
        Assert.Contains("Live", page.Find(".adminkit-entity-input-kind").TextContent, StringComparison.Ordinal);

        // The required kind has a value: no none option.
        Assert.DoesNotContain(string.Empty, selects["kind"].Instance.Options.Select(o => o.Value));

        await page.InvokeAsync(() => selects["size"].Instance.ValueChanged.InvokeAsync("1"));
        Service.WriteResult = AdminEntityWriteResult.Invalid(
            new Dictionary<string, string> { ["size"] = "Choose one of the options." },
            new Dictionary<string, string> { ["size"] = "not_an_option" });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        Assert.Equal(1, Assert.Single(Service.Writes).Values["size"]);
        Assert.Contains("Choose one of the options.", page.Find(".adminkit-entity-input-size").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_option_load_shows_the_load_error_on_the_form()
    {
        Service.ChoicesThrow = new AdminEntityException("gear", "options", timedOut: true);

        var page = Render<EntityNew>(p => p.Add(c => c.Entity, "gear"));

        Assert.NotNull(page.Find(".adminkit-entity-error"));
        Assert.Empty(page.FindComponents<AdminSelect<string>>());
    }
}
