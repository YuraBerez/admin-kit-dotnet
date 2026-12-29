using AdminKit.Entities;
using AdminKit.Modules;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using FakeAuthorization = AdminKit.Tests.Users.FakeAuthorization;

namespace AdminKit.Tests.Entities;

/// <summary>
/// The action bars, the export button and the deleted rows of the entity pages, with the built-in
/// delete and restore and a host action, the real runner and a fake entity service.
/// </summary>
public sealed class EntityActionPageTests : ShellTestContext
{
    private readonly AdminEntityCatalog _catalog;

    public EntityActionPageTests()
    {
        var options = new AdminEntityOptions<ShopItem> { DisplayName = "Items" };
        options.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update | AdminEntityOperations.Delete | AdminEntityOperations.Export;
        options.Column(p => p.Name).Search();
        options.Column(p => p.Price);
        options.Field(p => p.Name);
        options.SoftDelete(p => p.DeletedAt, "SoftDelete");
        options.AddAction(new AdminActionDefinition<AdminEntityRef>
        {
            Id = "entities.item.publish",
            Title = "Publish",
            Permission = "entities.item.update",
            RunAsync = (c, _) =>
            {
                Published.Add(c.Target.Id);
                return Task.FromResult(AdminActionResult.Success(message: "Published"));
            },
        });
        options.AddRowLink("Media", "/admin/items/media?id={id}", permission: "entities.item.update");
        options.AddRowLink("History", "/admin/items/history?id={id}");
        var entity = new AdminEntity<ShopDbContext, ShopItem>("item", options);
        var set = new AdminModuleSet(new ServiceCollection());
        foreach (var module in AdminBuiltInModules.Create())
        {
            set.Add(module, isBuiltIn: true);
        }

        set.AddEntity(entity);
        var modules = AdminModuleCatalog.Build(set.Freeze(), null);
        Assert.Empty(modules.Errors);
        _catalog = AdminEntityCatalog.Build([entity], modules.MenuGroups.Select(g => g.Id), modules.Actions);
        Assert.Empty(_catalog.Errors);
        Services.AddSingleton(modules);
        Services.AddSingleton(_catalog);
        Services.AddSingleton<IAdminEntityService>(Rows);
        Services.AddSingleton<AdminEntityValues>();
        Services.AddScoped<IAdminAuthorization>(_ => Access);
        Rows.Page = q => q.Deleted
            ? new AdminEntityPage([new AdminEntityRow("9", ["Old stool", 5m])], 1, false)
            : new AdminEntityPage([new AdminEntityRow("1", ["Lamp", 12m]), new AdminEntityRow("2", ["Chair", 80m])], 2, false);
        Rows.Record = id => new AdminEntityRecord(id, "Lamp", ["Lamp"], []);
        Render<MudPopoverProvider>();
    }

    internal FakeEntityService Rows { get; } = new();

    internal FakeAuthorization Access { get; } = new();

    internal List<string> Published { get; } = [];

    internal NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void With_delete_and_update_the_list_has_the_selection_the_bulk_delete_and_the_row_actions()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.update", "entities.item.delete"]);

        var page = List();

        Assert.Equal(2, page.FindAll(".adminkit-entity-select").Count);
        Assert.Equal(["Delete"], Buttons(page.Find(".adminkit-entities-bulk")));
        Assert.All(page.FindAll(".adminkit-entities-bulk .adminkit-action"), b => Assert.True(b.HasAttribute("disabled")));
        Assert.All(page.FindAll("td.adminkit-entity-actions"), td => Assert.Equal(["Publish"], Buttons(td)));
        Assert.NotNull(page.Find(".adminkit-entities-deleted"));
    }

    [Fact]
    public void With_read_only_the_list_has_no_selection_no_actions_no_export_and_no_deleted_switch()
    {
        Access.Allowed.Add("entities.item.read");

        var page = List();

        Assert.Empty(page.FindAll(".adminkit-entity-select"));
        Assert.Empty(page.FindAll(".adminkit-entities-bulk"));
        Assert.Empty(page.FindAll(".adminkit-entity-actions .adminkit-action"));
        Assert.Empty(page.FindAll("[data-action='export']"));
        Assert.Empty(page.FindAll(".adminkit-entities-deleted"));
    }

    [Fact]
    public void A_bulk_delete_runs_the_selected_rows_with_the_reason_and_reloads_the_list()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.delete"]);
        var page = List();
        var loads = Rows.Queries.Count;

        page.FindAll(".adminkit-entity-select input")[1].Change(true);
        page.Find(".adminkit-entities-bulk [data-adminkit-action='entities.item.delete']").Click();
        page.Find(".adminkit-action-reason input").Input("duplicates");
        page.Find(".adminkit-action-run").Click();

        page.WaitForAssertion(() => Assert.Equal(loads + 1, Rows.Queries.Count));
        var write = Assert.Single(Rows.Writes);
        Assert.Equal(("delete", "2", "duplicates"), (write.Operation, write.Id, write.Reason));
        Assert.Contains("Done: 1. Failed: 0.", page.Find(".adminkit-action-result").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_deleted_rows_show_without_a_link_and_with_the_restore_action_only()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.update", "entities.item.delete"]);
        var page = List();

        page.FindComponent<MudSwitch<bool>>().Find("input").Change(true);

        page.WaitForAssertion(() => Assert.True(Rows.Queries[^1].Deleted));
        Assert.Contains("deleted=true", Navigation.Uri, StringComparison.Ordinal);
        Assert.Equal("Old stool", page.Find("tr.adminkit-entity-row td").TextContent.Trim());
        Assert.Empty(page.FindAll("a.adminkit-entity-link"));
        Assert.Empty(page.FindAll(".adminkit-entity-select"));
        Assert.Empty(page.FindAll(".adminkit-entities-bulk"));
        Assert.Equal(["Restore"], Buttons(page.Find("td.adminkit-entity-actions")));

        page.Find("[data-adminkit-action='entities.item.restore']").Click();
        page.Find(".adminkit-action-reason input").Input("by mistake");
        page.Find(".adminkit-action-run").Click();

        page.WaitForAssertion(() => Assert.Equal([("restore", "9", "by mistake")], Rows.Writes.Select(w => (w.Operation, w.Id, w.Reason))));
        Assert.Equal("The row is restored.", page.Find(".adminkit-action-result").TextContent.Trim());
    }

    [Fact]
    public void The_url_cannot_open_the_deleted_rows_without_the_delete_permission()
    {
        Access.Allowed.Add("entities.item.read");
        Navigation.NavigateTo("entities/item?deleted=true");

        Render<EntityList>(p => p.Add(c => c.Entity, "item"));

        Assert.False(Rows.Queries[^1].Deleted);
    }

    [Fact]
    public async Task Export_asks_for_a_ticket_of_the_current_query_and_opens_the_endpoint()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.export"]);
        var page = List();
        await page.InvokeAsync(() => page.FindComponents<MudTextField<string>>().First(f => f.Instance.Class == "adminkit-entity-search").Instance.ValueChanged.InvokeAsync("lamp"));

        await page.Find("[data-action='export']").ClickAsync(new());

        Assert.Equal("lamp", Assert.Single(Rows.Exports).Search);
        Assert.EndsWith("/entities/item/export?t=ticket-1", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_export_shows_an_error_and_stays_on_the_page()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.export"]);
        var page = List();
        Rows.WriteThrow = new AdminEntityException("item", "export", timedOut: false);

        await page.Find("[data-action='export']").ClickAsync(new());

        Assert.Contains("adminkit-entities-export-error", page.Markup, StringComparison.Ordinal);
        Assert.EndsWith("/entities/item", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void The_detail_page_has_the_row_bar_with_the_host_row_action()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.update", "entities.item.delete"]);
        Navigation.NavigateTo("entities/item/details?id=1");
        var page = Render<EntityDetail>(p => p.Add(c => c.Entity, "item"));

        Assert.Equal(["Publish"], Buttons(page.Find(".adminkit-entity-row-actions")));
        page.Find("[data-adminkit-action='entities.item.publish']").Click();

        page.WaitForAssertion(() => Assert.Equal(["1"], Published));
        Assert.Equal("Published", page.Find(".adminkit-action-result").TextContent.Trim());
    }

    [Fact]
    public void Row_links_show_on_each_list_row_and_on_the_detail_page_for_an_admin_with_the_permission()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.update"]);

        var list = List();
        Navigation.NavigateTo("entities/item/details?id=1");
        var detail = Render<EntityDetail>(p => p.Add(c => c.Entity, "item"));

        foreach (var row in list.FindAll("tr.adminkit-entity-row"))
        {
            var id = row.GetAttribute("data-id");
            Assert.Equal([$"/admin/items/media?id={id}", $"/admin/items/history?id={id}"], row.QuerySelectorAll("a[data-row-link]").Select(a => a.GetAttribute("href")));
        }

        Assert.Equal(["Media", "History"], list.FindAll("tr.adminkit-entity-row")[0].QuerySelectorAll("a[data-row-link]").Select(a => a.TextContent.Trim()));
        Assert.Equal(["/admin/items/media?id=1", "/admin/items/history?id=1"], detail.FindAll(".adminkit-entity-row-actions a[data-row-link]").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_row_link_with_a_permission_is_hidden_without_it_and_the_link_without_one_stays()
    {
        Access.Allowed.Add("entities.item.read");

        var list = List();
        Navigation.NavigateTo("entities/item/details?id=1");
        var detail = Render<EntityDetail>(p => p.Add(c => c.Entity, "item"));

        Assert.All(list.FindAll("tr.adminkit-entity-row"), r => Assert.Equal(["History"], r.QuerySelectorAll("a[data-row-link]").Select(a => a.TextContent.Trim())));
        Assert.Equal(["History"], detail.FindAll("a[data-row-link]").Select(a => a.TextContent.Trim()));
    }

    [Fact]
    public void The_deleted_rows_have_no_row_links()
    {
        Access.Allowed.UnionWith(["entities.item.read", "entities.item.update", "entities.item.delete"]);
        var page = List();

        page.FindComponent<MudSwitch<bool>>().Find("input").Change(true);

        page.WaitForAssertion(() => Assert.True(Rows.Queries[^1].Deleted));
        Assert.Empty(page.FindAll("a[data-row-link]"));
    }

    private static List<string> Buttons(AngleSharp.Dom.IElement root) => [.. root.QuerySelectorAll(".adminkit-action").Select(b => b.TextContent.Trim())];

    private IRenderedComponent<EntityList> List()
    {
        Navigation.NavigateTo("entities/item");
        return Render<EntityList>(p => p.Add(c => c.Entity, "item"));
    }
}
