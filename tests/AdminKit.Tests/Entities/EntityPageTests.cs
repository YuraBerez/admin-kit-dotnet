using AdminKit.Components;
using AdminKit.Entities;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Tests.Entities;

/// <summary>An entity service that returns set rows and records the queries.</summary>
internal sealed class FakeEntityService : IAdminEntityService
{
    public List<AdminEntityQuery> Queries { get; } = [];

    public Func<AdminEntityQuery, AdminEntityPage> Page { get; set; } = _ => new AdminEntityPage([], 0, false);

    public Func<string, AdminEntityRecord?> Record { get; set; } = _ => null;

    public Exception? Throw { get; set; }

    /// <summary>When set, the next search returns this task (and clears it).</summary>
    public Task<AdminEntityPage>? Next { get; set; }

    public Task<AdminEntityPage> SearchAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default)
    {
        Queries.Add(query);
        if (Next is { } next)
        {
            Next = null;
            return next;
        }

        return Throw is { } ex ? Task.FromException<AdminEntityPage>(ex) : Task.FromResult(Page(query));
    }

    public Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default) =>
        Throw is { } ex ? Task.FromException<AdminEntityRecord?>(ex) : Task.FromResult(Record(id));

    public Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, AdminSensitiveRead sensitiveRead, CancellationToken cancellationToken = default) =>
        FindAsync(entity, id, cancellationToken);

    /// <summary>The writes: the operation, the ID, the values, the version and the reason.</summary>
    public List<(string Operation, string? Id, IReadOnlyDictionary<string, object?> Values, IReadOnlyList<object?>? Version, string? Reason)> Writes { get; } = [];

    /// <summary>The result of the next writes.</summary>
    public AdminEntityWriteResult WriteResult { get; set; } = AdminEntityWriteResult.Success("7");

    public Exception? WriteThrow { get; set; }

    public Task<AdminEntityWriteResult> CreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken = default) =>
        Write("create", null, values, null, reason);

    public Task<AdminEntityWriteResult> UpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken = default) =>
        Write("update", id, changes, version, reason);

    public Task<AdminEntityWriteResult> DeleteAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken = default) =>
        Write("delete", id, new Dictionary<string, object?>(), null, reason);

    public Task<AdminEntityWriteResult> RestoreAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken = default) =>
        Write("restore", id, new Dictionary<string, object?>(), null, reason);

    /// <summary>The keys that the scope guard finds; null finds every key.</summary>
    public HashSet<string>? InScope { get; set; }

    public List<string> Guarded { get; } = [];

    public Task<bool> InScopeAsync(AdminEntity entity, string id, bool deleted, CancellationToken cancellationToken = default) =>
        InScopeAsync(entity, id, cancellationToken);

    public Task<AdminEntityWriteResult> PreviewCreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken = default) =>
        Task.FromResult(WriteResult);

    public Task<AdminEntityWriteResult> PreviewUpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken = default) =>
        Task.FromResult(WriteResult);

    public Task<bool> InScopeAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default)
    {
        Guarded.Add(id);
        return Task.FromResult(InScope is null || InScope.Contains(id));
    }

    /// <summary>The queries of the prepared exports.</summary>
    public List<AdminEntityQuery> Exports { get; } = [];

    public Task<string> PrepareExportAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default)
    {
        Exports.Add(query);
        return WriteThrow is { } ex ? Task.FromException<string>(ex) : Task.FromResult("ticket-1");
    }

    public Task<AdminEntityExportResult> ExportAsync(AdminEntity entity, AdminEntityQuery query, Stream output, Action? starting, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>The reference searches: the field key and the text.</summary>
    public List<(string Field, string? Text)> ReferenceSearches { get; } = [];

    public Func<string?, IReadOnlyList<AdminPickerItem>> Options { get; set; } = _ => [];

    public Task<AdminPickerPage> SearchReferenceAsync(AdminEntity entity, string field, string? text, int skip = 0, int take = 10, CancellationToken cancellationToken = default)
    {
        ReferenceSearches.Add((field, text));
        return Task.FromResult(new AdminPickerPage(Options(text), hasMore: false));
    }

    /// <summary>When set, the option loads fail with it.</summary>
    public Exception? ChoicesThrow { get; set; }

    /// <summary>The members whose options were loaded.</summary>
    public List<string> ChoiceLoads { get; } = [];

    public Task<IReadOnlyList<AdminEntityChoice>> ChoicesAsync(AdminEntity entity, AdminEntityMember member, CancellationToken cancellationToken = default)
    {
        ChoiceLoads.Add(member.Key);
        if (ChoicesThrow is { } ex)
        {
            return Task.FromException<IReadOnlyList<AdminEntityChoice>>(ex);
        }

        return member.Select is { } select ? select.LoadAsync(new ServiceCollection().BuildServiceProvider(), cancellationToken) : Task.FromResult<IReadOnlyList<AdminEntityChoice>>([]);
    }

    private Task<AdminEntityWriteResult> Write(string operation, string? id, IReadOnlyDictionary<string, object?> values, IReadOnlyList<object?>? version, string? reason)
    {
        Writes.Add((operation, id, values, version, reason));
        return WriteThrow is { } ex ? Task.FromException<AdminEntityWriteResult>(ex) : Task.FromResult(WriteResult);
    }
}

public abstract class EntityShellContext : ShellTestContext
{
    protected EntityShellContext()
    {
        var options = new AdminEntityOptions<ShopItem> { DisplayName = "Items", Operations = AdminEntityOperations.Read | AdminEntityOperations.Export };
        options.Column(p => p.Name).Search().Sort();
        options.Column(p => p.Status).Filter();
        options.Column(p => p.Price).Sort().Filter(AdminFilterKind.Range);
        options.Column(p => p.UpdatedAt).Filter();
        options.Column(p => p.Secret).Sensitive();
        options.Column(p => p.Place.City).Filter(AdminFilterKind.Exact);
        options.Field(p => p.Name);
        options.Field(p => p.Secret).Sensitive();
        options.Children(p => p.Tags, c => c.Column(t => t.Text, "Tag"));
        Catalog = AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, ShopItem>("item", options)], []);
        Assert.Empty(Catalog.Errors);
        Services.AddSingleton(Catalog);
        Services.AddSingleton<IAdminEntityService>(Service);
        Services.AddSingleton<AdminEntityValues>();
    }

    internal AdminEntityCatalog Catalog { get; }

    internal FakeEntityService Service { get; } = new();

    internal NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();
}

public sealed class EntityListTests : EntityShellContext
{
    [Fact]
    public void The_list_shows_the_columns_masks_the_sensitive_member_and_links_the_first_column()
    {
        Service.Page = _ => new AdminEntityPage([new AdminEntityRow("7", ["Lamp", ShopStatus.Active, 12.5m, null, AdminEntityValues.Masked, "Berlin"])], 1, false);

        var page = Render();

        Assert.Equal("Items", page.Find("h1").TextContent.Trim());
        Assert.Equal(["Name", "Status", "Price", "Updated at (UTC)", "Secret", "City"], page.FindAll(".adminkit-entities thead th").Select(th => th.TextContent.Trim()));
        Assert.Equal(["Lamp", "Active", "12.5", "—", "***", "Berlin"], page.FindAll("tr.adminkit-entity-row td").Select(td => td.TextContent.Trim()));
        Assert.Equal("entities/item/details?id=7", page.Find("a.adminkit-entity-link").GetAttribute("href"));
        Assert.Contains("Page 1 of 1 (1 rows)", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_date_and_time_column_names_its_zone_and_the_filters_and_the_export_say_UTC()
    {
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin", Dashboard = { TimeZone = "Europe/Kyiv" } }));
        var access = new AdminKit.Tests.Users.FakeAuthorization();
        access.Allowed.UnionWith(["entities.item.read", "entities.item.export"]);
        Services.AddScoped<IAdminAuthorization>(_ => access);
        Service.Page = _ => new AdminEntityPage([new AdminEntityRow("7", ["Lamp", ShopStatus.Active, 12.5m, new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero), AdminEntityValues.Masked, "Berlin"])], 1, false);

        var page = Render();

        Assert.Contains("Updated at (Europe/Kyiv)", page.FindAll(".adminkit-entities thead th").Select(th => th.TextContent.Trim()));
        var cell = page.Find("tr.adminkit-entity-row td[data-column=updated_at]");
        Assert.Equal("2026-07-01 13:00", cell.TextContent.Trim());
        Assert.Equal("UTC+03:00", cell.GetAttribute("title"));
        Assert.Contains("Updated at (UTC)", page.Markup, StringComparison.Ordinal);
        Assert.Equal("The CSV file and the date filters use UTC.", page.Find(".adminkit-entity-export-note").TextContent);
    }

    [Fact]
    public void The_query_string_gives_the_choice_and_range_filters_the_sort_and_the_page()
    {
        Navigation.NavigateTo("entities/item?f.status=Active&f.price.min=10&f.price.max=20.5&f.updated_at.max=2026-12-04&sort=price&dir=desc&page=3&size=50");

        Render();

        var query = Service.Queries[^1];
        Assert.Equal(ShopStatus.Active, query.Filters["status"].Value);
        Assert.Equal((10m, 20.5m), ((decimal)query.Filters["price"].Min!, (decimal)query.Filters["price"].Max!));
        Assert.Null(query.Filters["updated_at"].Min);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero).AddTicks(-1), query.Filters["updated_at"].Max);
        Assert.Equal(("price", true, 2, 50), (query.SortBy, query.SortDescending, query.PageIndex, query.PageSize));
        Assert.Null(query.Search);
    }

    [Fact]
    public void Query_string_values_that_do_not_fit_are_ignored_and_text_filters_never_come_from_the_url()
    {
        Navigation.NavigateTo("entities/item?f.status=Gone&f.price.min=x&f.place_city=Berlin&f.name=Lamp&sort=secret&page=0&size=7&search=lamp");

        Render();

        var query = Service.Queries[^1];
        Assert.Empty(query.Filters);
        Assert.Null(query.SortBy);
        Assert.Equal((0, 25), (query.PageIndex, query.PageSize));
        Assert.Null(query.Search);
    }

    [Fact]
    public async Task The_search_and_a_text_filter_stay_out_of_the_url()
    {
        var page = Render();

        await page.InvokeAsync(() => page.FindComponents<MudTextField<string>>().First(f => f.Instance.Class == "adminkit-entity-search").Instance.ValueChanged.InvokeAsync("lamp"));
        await page.InvokeAsync(() => page.FindComponents<MudTextField<string>>().First(f => f.Instance.Class == "adminkit-entity-filter" && f.Instance.Label == "City").Instance.ValueChanged.InvokeAsync("Berlin"));

        var query = Service.Queries[^1];
        Assert.Equal("lamp", query.Search);
        Assert.Equal("Berlin", query.Filters["place_city"].Value);
        Assert.DoesNotContain("lamp", Navigation.Uri, StringComparison.Ordinal);
        Assert.DoesNotContain("Berlin", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_url_filter_with_bad_text_shows_an_error_and_is_not_applied()
    {
        var page = Render();
        var before = Service.Queries.Count;

        await page.InvokeAsync(() => page.FindComponents<MudTextField<string>>().First(f => f.Instance.Label == "Price from").Instance.ValueChanged.InvokeAsync("ten"));

        Assert.Equal(before, Service.Queries.Count);
        Assert.Contains("Not a valid value", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("ten", Navigation.Uri, StringComparison.Ordinal);

        await page.InvokeAsync(() => page.FindComponents<MudTextField<string>>().First(f => f.Instance.Label == "Price from").Instance.ValueChanged.InvokeAsync("10"));

        Assert.Equal(10m, Service.Queries[^1].Filters["price"].Min);
        Assert.Contains("f.price.min=10", Navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_count_the_next_button_follows_has_more()
    {
        Service.Page = _ => new AdminEntityPage([new AdminEntityRow("1", ["A", null, null, null, null, null])], null, true);

        var page = Render();

        Assert.Contains("Page 1", page.Find(".adminkit-entities-page").TextContent, StringComparison.Ordinal);
        Assert.False(page.FindComponents<MudButton>().First(b => b.Instance.Class == "adminkit-entities-next").Instance.Disabled);
    }

    [Fact]
    public void A_failed_or_slow_load_shows_an_error_with_retry()
    {
        Service.Throw = new AdminEntityException("item", "search", timedOut: true);

        var page = Render();

        Assert.Contains("The database did not answer in time.", page.Find(".adminkit-entities-error").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stale_load_that_fails_is_dropped_and_the_newer_rows_stay()
    {
        var stale = new TaskCompletionSource<AdminEntityPage>();
        Service.Next = stale.Task;
        Service.Page = _ => new AdminEntityPage([new AdminEntityRow("1", ["Fresh", null, null, null, null, null])], 1, false);
        var page = Render();

        // A newer load starts and ends; then the first load fails late.
        await page.InvokeAsync(() => page.FindComponents<MudTextField<string>>().First(f => f.Instance.Class == "adminkit-entity-search").Instance.ValueChanged.InvokeAsync("x"));
        await page.InvokeAsync(() => stale.SetException(new AdminEntityException("item", "search", timedOut: false)));

        // An exception that escapes the page would end the circuit.
        Assert.False(Renderer.UnhandledException.IsCompleted, Renderer.UnhandledException.IsCompleted ? (await Renderer.UnhandledException).ToString() : null);
        Assert.Contains("Fresh", page.Find("tr.adminkit-entity-row").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-entities-error"));
    }

    [Fact]
    public void An_unknown_key_renders_nothing_and_never_calls_the_service()
    {
        var page = Render<EntityList>(p => p.Add(c => c.Entity, "Item"));

        Assert.Empty(page.Markup.Trim());
        Assert.Empty(Service.Queries);
    }

    private IRenderedComponent<EntityList> Render()
    {
        Render<MudPopoverProvider>();
        return Render<EntityList>(p => p.Add(c => c.Entity, "item"));
    }
}

public sealed class EntityDetailTests : EntityShellContext
{
    [Fact]
    public void The_detail_page_shows_the_title_the_fields_and_the_children()
    {
        Service.Record = id => id == "7"
            ? new AdminEntityRecord("7", "Desk lamp", ["Desk lamp", AdminEntityValues.Masked], [new AdminEntityChildRows(Catalog.Find("item")!.Children[0], [["small"], ["large"]], More: true)])
            : null;

        var page = Render("7");

        Assert.Equal("Desk lamp", page.Find("h1").TextContent.Trim());
        Assert.Equal(["Desk lamp", "***"], page.FindAll(".adminkit-entity-fields td").Select(td => td.TextContent.Trim()));
        Assert.Equal(["small", "large"], page.FindAll(".adminkit-entity-child-row td").Select(td => td.TextContent.Trim()));
        Assert.Contains("Only the first 200 rows are shown.", page.Markup, StringComparison.Ordinal);
        Assert.Equal("entities/item", page.Find("[data-action='back']").GetAttribute("href"));
    }

    [Fact]
    public void An_unknown_id_shows_not_found()
    {
        var page = Render("8");

        Assert.Contains("The row was not found.", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-entity-fields"));
    }

    private IRenderedComponent<EntityDetail> Render(string id)
    {
        Navigation.NavigateTo("entities/item/details?id=" + id);
        return Render<EntityDetail>(p => p.Add(c => c.Entity, "item"));
    }
}
