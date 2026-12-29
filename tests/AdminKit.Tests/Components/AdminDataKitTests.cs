using AdminKit.Actors;
using AdminKit.Components;
using AdminKit.Tests.Shell;
using AdminKit.Tests.Users;
using AdminKit.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace AdminKit.Tests.Components;

public sealed class AdminDataKitTests : ShellTestContext
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    public AdminDataKitTests() => Services.AddSingleton(new AdminDataTableTiming { SearchDelay = Debounce, Time = Time });

    private sealed record Row(string Id, string Name, string Note);

    private delegate Task<AdminDataPage<Row>> Loader(AdminDataRequest request, CancellationToken token);

    private static AdminDataPage<Row> Rows(int count, long? total = null, string? next = null, int from = 1) => new()
    {
        Items = [.. Enumerable.Range(from, count).Select(i => new Row("id-" + i, "Name " + i, "A long note of row " + i))],
        TotalCount = total,
        HasNext = next is not null,
        NextCursor = next,
    };

    private static RenderFragment Columns() => builder =>
    {
        builder.OpenComponent<AdminColumn<Row>>(0);
        builder.AddAttribute(1, "Title", "Name");
        builder.AddAttribute(2, "Key", "name");
        builder.AddAttribute(3, "RowHeader", true);
        builder.AddAttribute(4, "Value", (Func<Row, string?>)(r => r.Name));
        builder.CloseComponent();
        builder.OpenComponent<AdminColumn<Row>>(5);
        builder.AddAttribute(6, "Title", "Note");
        builder.AddAttribute(7, "Priority", AdminColumnPriority.Low);
        builder.AddAttribute(8, "Truncate", 10);
        builder.AddAttribute(9, "Value", (Func<Row, string?>)(r => r.Note));
        builder.CloseComponent();
    };

    private IRenderedComponent<AdminDataTable<Row>> RenderTable(Loader load, bool searchable = false, RenderFragment<Row>? actions = null, int? pageSize = null) =>
        Render<AdminDataTable<Row>>(p => p
            .Add(x => x.Load, (r, t) => load(r, t))
            .Add(x => x.RowKey, r => r.Id)
            .Add(x => x.Caption, "Orders")
            .Add(x => x.Searchable, searchable)
            .Add(x => x.Columns, Columns())
            .Add(x => x.PageSize, pageSize)
            .Add(x => x.RowActions, actions));

    private static Loader Ok(List<AdminDataRequest> seen, Func<AdminDataRequest, AdminDataPage<Row>> page) => (r, _) =>
    {
        seen.Add(r);
        return Task.FromResult(page(r));
    };

    [Fact]
    public void The_density_and_the_sticky_header_are_classes_and_the_defaults_add_none()
    {
        var plain = RenderTable(Ok([], _ => Rows(1, total: 1)));
        plain.WaitForAssertion(() => Assert.Single(plain.FindAll("tbody tr")));
        Assert.Equal("adminkit-table", plain.Find("table").ClassName);
        Assert.Equal("adminkit-datatable-box", plain.Find(".adminkit-datatable-box").ClassName);

        var table = Render<AdminDataTable<Row>>(p => p
            .Add(x => x.Load, (r, t) => Task.FromResult(Rows(1, total: 1)))
            .Add(x => x.RowKey, r => r.Id)
            .Add(x => x.Caption, "Orders")
            .Add(x => x.Density, AdminDataTableDensity.Compact)
            .Add(x => x.StickyHeader, true)
            .Add(x => x.Columns, Columns()));
        table.WaitForAssertion(() => Assert.Single(table.FindAll("tbody tr")));
        Assert.Contains("adminkit-table-compact", table.Find("table").ClassList);
        Assert.Contains("adminkit-datatable-sticky", table.Find(".adminkit-datatable-box").ClassList);
    }

    // --- table semantics ---

    [Fact]
    public void The_first_load_asks_for_page_1_and_the_table_has_real_semantics()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, _ => Rows(3, total: 3)));

        table.WaitForAssertion(() => Assert.Equal(3, table.FindAll("tbody tr").Count));
        var request = Assert.Single(seen);
        Assert.Equal(1, request.Page);
        Assert.Equal(25, request.PageSize);
        Assert.Null(request.Cursor);
        Assert.Null(request.Search);
        Assert.Equal("Orders", table.Find("caption").TextContent);
        Assert.Equal(["Name", "Note"], table.FindAll("thead th").Select(h => h.TextContent.Trim().Split('\n')[0].Trim()));
        Assert.All(table.FindAll("thead th"), h => Assert.Equal("col", h.GetAttribute("scope")));
        Assert.Equal(3, table.FindAll("tbody th[scope=row]").Count);
        Assert.Equal("table", table.Find("table").GetAttribute("role"));
        Assert.Equal("Name", table.Find("tbody th").GetAttribute("data-label"));
        Assert.Equal("false", table.Find(".adminkit-datatable-box").GetAttribute("aria-busy"));
    }

    [Fact]
    public void A_long_value_is_cut_with_the_full_text_in_a_tooltip_and_a_low_priority_column_has_its_class()
    {
        var table = RenderTable(Ok([], _ => Rows(1, total: 1)));

        table.WaitForAssertion(() => Assert.NotEmpty(table.FindAll(".adminkit-truncated")));
        var cut = table.Find(".adminkit-truncated");
        Assert.Equal("A long note of row 1", cut.GetAttribute("title"));
        Assert.Equal("0", cut.GetAttribute("tabindex"));
        Assert.Equal("A long not…", cut.TextContent);
        Assert.NotEmpty(table.FindAll("th.adminkit-col-low"));
        Assert.NotEmpty(table.FindAll("td.adminkit-col-low"));
    }

    [Fact]
    public void Row_actions_get_a_last_cell_and_a_header_that_assistive_tools_read()
    {
        var table = RenderTable(Ok([], _ => Rows(2, total: 2)), actions: row => b => b.AddMarkupContent(0, $"<button aria-label=\"Delete {row.Name}\">x</button>"));

        table.WaitForAssertion(() => Assert.Equal(2, table.FindAll("tbody .adminkit-col-actions").Count));
        Assert.Equal(["Delete Name 1", "Delete Name 2"], table.FindAll("tbody button").Select(b => b.GetAttribute("aria-label")));
        Assert.Equal("Actions", table.Find("thead .adminkit-col-actions .adminkit-sr-only").TextContent);
    }

    // --- sort ---

    [Fact]
    public void A_sort_header_cycles_ascending_descending_none_and_returns_to_page_1()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, _ => Rows(2, total: 120)));
        table.WaitForAssertion(() => Assert.Equal(2, table.FindAll("tbody tr").Count));
        Assert.Equal("none", table.Find("thead th").GetAttribute("aria-sort"));
        Assert.Null(table.FindAll("thead th")[1].GetAttribute("aria-sort"));
        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal(2, seen.Last().Page));

        table.Find(".adminkit-sort").Click();
        table.WaitForAssertion(() => Assert.Equal("name", seen.Last().SortKey));
        Assert.False(seen.Last().Descending);
        Assert.Equal(1, seen.Last().Page);
        Assert.Equal("ascending", table.Find("thead th").GetAttribute("aria-sort"));

        table.Find(".adminkit-sort").Click();
        table.WaitForAssertion(() => Assert.True(seen.Last().Descending));
        Assert.Equal("descending", table.Find("thead th").GetAttribute("aria-sort"));

        table.Find(".adminkit-sort").Click();
        table.WaitForAssertion(() => Assert.Null(seen.Last().SortKey));
        Assert.Equal("none", table.Find("thead th").GetAttribute("aria-sort"));
    }

    // --- search and debounce ---

    [Fact]
    public void The_search_waits_for_the_delay_after_the_last_key_and_resets_the_page()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, _ => Rows(2, total: 120)), searchable: true);
        table.WaitForAssertion(() => Assert.Single(seen));
        var initial = seen.Count;
        Assert.Equal("200", table.Find(".adminkit-datatable-search input").GetAttribute("maxlength"));
        Assert.Equal(TimeSpan.FromMilliseconds(300), AdminDataTable<Row>.DefaultSearchDelay);

        table.Find(".adminkit-datatable-search input").Input("ad");
        Time.Advance(TimeSpan.FromMilliseconds(250));
        table.Find(".adminkit-datatable-search input").Input("ada");
        Time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Equal(initial, seen.Count);

        Time.Advance(TimeSpan.FromMilliseconds(60));
        table.WaitForAssertion(() => Assert.Equal(initial + 1, seen.Count));
        Assert.Equal("ada", seen.Last().Search);
        Assert.Null(seen[0].Search);
        Assert.Equal(1, seen.Last().Page);
    }

    [Fact]
    public void A_search_with_no_match_says_no_results_and_an_empty_table_says_empty()
    {
        var table = RenderTable((r, _) => Task.FromResult(new AdminDataPage<Row> { Items = [], TotalCount = 0 }), searchable: true);
        table.WaitForAssertion(() => Assert.Equal("Nothing to show yet.", table.Find(".adminkit-state-empty p").TextContent.Trim()));

        table.Find(".adminkit-datatable-search input").Input("zzz");
        Time.Advance(Debounce);

        table.WaitForAssertion(() => Assert.Equal("No results for this filter.", table.Find(".adminkit-state-empty p").TextContent.Trim()));
    }

    [Fact]
    public async Task A_search_timer_that_fires_after_dispose_does_nothing()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, _ => Rows(1, total: 1)), searchable: true);
        table.WaitForAssertion(() => Assert.Single(seen));
        table.Find(".adminkit-datatable-search input").Input("ada");

        await DisposeComponentsAsync();
        Time.Advance(Debounce * 3);
        await Task.Delay(50);

        Assert.Single(seen);
    }

    // --- overlap and dispose ---

    [Fact]
    public async Task The_result_of_an_older_request_is_dropped_even_when_it_finishes_last()
    {
        var gates = new List<TaskCompletionSource<AdminDataPage<Row>>>();
        var tokens = new List<CancellationToken>();
        var table = RenderTable((r, t) =>
        {
            var gate = new TaskCompletionSource<AdminDataPage<Row>>();
            gates.Add(gate);
            tokens.Add(t);
            return gate.Task;
        });
        table.WaitForAssertion(() => Assert.Single(gates));
        gates[0].SetResult(Rows(2, total: 2));
        table.WaitForAssertion(() => Assert.Equal(2, table.FindAll("tbody tr").Count));

        table.Find(".adminkit-sort").Click();       // request 2 (sort name)
        table.WaitForAssertion(() => Assert.Equal(2, gates.Count));
        table.Find(".adminkit-sort").Click();       // request 3 (descending) replaces request 2
        table.WaitForAssertion(() => Assert.Equal(3, gates.Count));
        Assert.True(tokens[1].IsCancellationRequested);
        Assert.False(tokens[2].IsCancellationRequested);

        gates[2].SetResult(Rows(1, total: 1, from: 30));
        table.WaitForAssertion(() => Assert.Equal("Name 30", table.Find("tbody th").TextContent.Trim()));
        gates[1].SetResult(Rows(1, total: 1, from: 20));
        await Task.Delay(50);

        Assert.Equal("Name 30", table.Find("tbody th").TextContent.Trim());
    }

    [Fact]
    public async Task Dispose_during_a_load_cancels_the_call_and_a_late_result_does_not_throw_or_render()
    {
        var gate = new TaskCompletionSource<AdminDataPage<Row>>();
        var token = CancellationToken.None;
        var table = RenderTable((r, t) =>
        {
            token = t;
            return gate.Task;
        });
        table.WaitForAssertion(() => Assert.NotEqual(CancellationToken.None, token));
        var renders = table.RenderCount;

        await DisposeComponentsAsync();
        gate.SetResult(Rows(2, total: 2));
        await Task.Delay(50);

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(renders, table.RenderCount);
    }

    [Fact]
    public async Task A_load_that_ends_with_a_cancel_after_dispose_is_swallowed()
    {
        var cancelled = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        RenderTable(async (r, t) =>
        {
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, t);
            }
            finally
            {
                cancelled.SetResult();
            }

            return Rows(1);
        });
        await started.Task;

        await DisposeComponentsAsync();
        await Task.Delay(50);

        Assert.True(cancelled.Task.IsCompleted);
    }

    // --- error ---

    [Fact]
    public void A_failed_load_keeps_the_old_rows_shows_a_reference_and_retry_loads_again()
    {
        var calls = 0;
        var table = RenderTable((r, _) => ++calls == 2 ? throw new InvalidOperationException("secret detail") : Task.FromResult(Rows(2, total: 120)));
        table.WaitForAssertion(() => Assert.Equal(2, table.FindAll("tbody tr").Count));

        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.NotEmpty(table.FindAll(".adminkit-state-error")));

        Assert.Equal(2, table.FindAll("tbody tr").Count);
        Assert.DoesNotContain("secret detail", table.Markup, StringComparison.Ordinal);
        Assert.Matches("Reference: [0-9a-f]{8}", table.Find(".adminkit-state-reference").TextContent);
        Assert.Equal("1-25 of 120", table.Find(".adminkit-pager-range").TextContent);
        table.Find(".adminkit-state-error button").Click();
        table.WaitForAssertion(() => Assert.Empty(table.FindAll(".adminkit-state-error")));
        Assert.Equal(3, calls);
    }

    // --- paging ---

    [Fact]
    public void The_pager_shows_the_range_with_a_total_and_pages_by_number()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, r => Rows(r.Page == 5 ? 20 : 25, total: 120, from: (r.Page - 1) * 25 + 1)));
        table.WaitForAssertion(() => Assert.Equal("1-25 of 120", table.Find(".adminkit-pager-range").TextContent));
        Assert.True(table.Find(".adminkit-pager-previous").HasAttribute("disabled"));
        Assert.Equal("Next page", table.Find(".adminkit-pager-next").GetAttribute("aria-label"));

        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal(2, seen.Last().Page));
        Assert.Equal("26-50 of 120", table.Find(".adminkit-pager-range").TextContent);
        Assert.Equal("1-25 of 120", table.Find("p[aria-live=polite]").TextContent.Replace("26-50", "1-25"));
        Assert.Equal("Pagination", table.Find("nav").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_page_size_change_resets_to_page_1_and_is_capped_at_100()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, _ => Rows(2, total: 500)));
        table.WaitForAssertion(() => Assert.Single(seen));
        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal(2, seen.Last().Page));

        table.InvokeAsync(() => table.FindComponent<AdminPager>().Instance.PageSizeChanged.InvokeAsync(5000));

        table.WaitForAssertion(() => Assert.Equal(100, seen.Last().PageSize));
        Assert.Equal(1, seen.Last().Page);
    }

    [Fact]
    public void After_a_delete_a_page_beyond_the_last_one_goes_back_to_the_last_page()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, r => r.Page == 3 ? new AdminDataPage<Row> { Items = [], TotalCount = 15 } : Rows(5, total: 25)), pageSize: 10);
        table.WaitForAssertion(() => Assert.Single(seen));
        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal(2, seen.Last().Page));
        table.Find(".adminkit-pager-next").Click();

        table.WaitForAssertion(() => Assert.Equal(4, seen.Count));
        Assert.Equal([1, 2, 3, 2], seen.Select(r => r.Page));
        Assert.Equal(5, table.FindAll("tbody tr").Count);
    }

    [Fact]
    public void Cursor_mode_keeps_a_stack_so_back_works_for_a_forward_only_host_and_a_sort_resets_it()
    {
        var seen = new List<AdminDataRequest>();
        var table = RenderTable(Ok(seen, r => Rows(25, next: (r.Cursor ?? "") + "n")));
        table.WaitForAssertion(() => Assert.Single(seen));
        Assert.Equal("25 rows", table.Find(".adminkit-pager-range").TextContent);
        Assert.True(table.Find(".adminkit-pager-previous").HasAttribute("disabled"));

        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal("n", seen.Last().Cursor));
        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal("nn", seen.Last().Cursor));
        table.Find(".adminkit-pager-previous").Click();
        table.WaitForAssertion(() => Assert.Equal(4, seen.Count));
        Assert.Equal("n", seen.Last().Cursor);
        table.Find(".adminkit-pager-previous").Click();
        table.WaitForAssertion(() => Assert.Equal(5, seen.Count));
        Assert.Null(seen.Last().Cursor);

        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal("n", seen.Last().Cursor));
        table.Find(".adminkit-sort").Click();
        table.WaitForAssertion(() => Assert.Equal("name", seen.Last().SortKey));
        Assert.Null(seen.Last().Cursor);
        Assert.True(table.Find(".adminkit-pager-previous").HasAttribute("disabled"));
    }

    [Fact]
    public void A_previous_cursor_from_the_host_wins_over_the_stack_and_a_rejected_cursor_retries_from_the_first_page()
    {
        var seen = new List<AdminDataRequest>();
        var reject = false;
        var table = RenderTable((r, _) =>
        {
            seen.Add(r);
            if (reject && r.Cursor == "bad")
            {
                throw new InvalidOperationException("expired");
            }

            return Task.FromResult(new AdminDataPage<Row> { Items = Rows(2).Items, HasNext = true, NextCursor = r.Cursor is null ? "a" : "bad", PreviousCursor = r.Cursor is null ? null : "host-prev" });
        });
        table.WaitForAssertion(() => Assert.Single(seen));
        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal("a", seen.Last().Cursor));
        table.Find(".adminkit-pager-previous").Click();
        table.WaitForAssertion(() => Assert.Equal("host-prev", seen.Last().Cursor));

        reject = true;
        table.Find(".adminkit-pager-next").Click();
        table.WaitForAssertion(() => Assert.Equal("bad", seen.Last().Cursor));
        table.WaitForAssertion(() => Assert.NotEmpty(table.FindAll(".adminkit-state-error")));
        table.Find(".adminkit-state-error button").Click();

        table.WaitForAssertion(() => Assert.Null(seen.Last().Cursor));
    }

    [Fact]
    public void A_slow_load_keeps_the_rows_with_aria_busy()
    {
        var gates = new List<TaskCompletionSource<AdminDataPage<Row>>>();
        var table = RenderTable((r, _) =>
        {
            var gate = new TaskCompletionSource<AdminDataPage<Row>>();
            gates.Add(gate);
            return gate.Task;
        });
        gates[0].SetResult(Rows(2, total: 50));
        table.WaitForAssertion(() => Assert.Equal(2, table.FindAll("tbody tr").Count));

        table.Find(".adminkit-pager-next").Click();

        table.WaitForAssertion(() => Assert.Equal("true", table.Find(".adminkit-datatable-box").GetAttribute("aria-busy")));
        Assert.Equal(2, table.FindAll("tbody tr").Count);
        Assert.NotEmpty(table.FindAll(".adminkit-datatable-progress"));
    }

    // --- pager alone ---

    [Fact]
    public void A_standalone_pager_in_cursor_mode_calls_next_and_previous()
    {
        var next = 0;
        var previous = 0;
        var pager = Render<AdminPager>(p => p
            .Add(x => x.Mode, AdminPagerMode.Cursor)
            .Add(x => x.RowCount, 10)
            .Add(x => x.HasNext, true)
            .Add(x => x.HasPrevious, true)
            .Add(x => x.OnNext, () => next++)
            .Add(x => x.OnPrevious, () => previous++));

        pager.Find(".adminkit-pager-next").Click();
        pager.Find(".adminkit-pager-previous").Click();

        Assert.Equal((1, 1), (next, previous));
        Assert.Equal("10 rows", pager.Find(".adminkit-pager-range").TextContent);
    }

    [Fact]
    public void An_empty_total_says_no_rows()
    {
        var pager = Render<AdminPager>(p => p.Add(x => x.TotalCount, 0L));

        Assert.Equal("No rows", pager.Find(".adminkit-pager-range").TextContent);
        Assert.True(pager.Find(".adminkit-pager-next").HasAttribute("disabled"));
    }

    // --- status chip, id ---

    [Theory]
    [InlineData(AdminStatusTone.Success, "success")]
    [InlineData(AdminStatusTone.Warning, "warning")]
    [InlineData(AdminStatusTone.Error, "error")]
    [InlineData(AdminStatusTone.Neutral, "neutral")]
    public void A_status_chip_has_text_an_icon_and_a_tone_class(AdminStatusTone tone, string css)
    {
        var chip = Render<AdminStatusChip>(p => p.Add(x => x.Text, "Active").Add(x => x.Tone, tone));

        Assert.Contains("Active", chip.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(chip.FindAll(".adminkit-status-" + css));
        Assert.NotEmpty(chip.FindAll("svg"));
    }

    [Fact]
    public void An_id_shows_the_first_8_characters_with_the_full_id_in_a_tooltip_and_copies_it()
    {
        JSInterop.Mode = JSRuntimeMode.Strict;
        var copy = JSInterop.SetupVoid("navigator.clipboard.writeText", "0123456789abcdef");
        copy.SetVoidResult();
        var id = Render<AdminId>(p => p.Add(x => x.Value, "0123456789abcdef"));

        Assert.Equal("01234567", id.Find("code").TextContent);
        Assert.Equal("0123456789abcdef", id.Find("code").GetAttribute("title"));
        Assert.Equal("Copy ID 01234567", id.Find("button").GetAttribute("aria-label"));
        id.Find("button").Click();

        copy.VerifyInvoke("navigator.clipboard.writeText");
    }

    [Fact]
    public void A_failed_copy_hides_the_button()
    {
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.SetupVoid("navigator.clipboard.writeText", "abc").SetException(new JSException("not allowed"));
        var id = Render<AdminId>(p => p.Add(x => x.Value, "abc"));

        id.Find("button").Click();

        Assert.Empty(id.FindAll("button"));
        Assert.Equal("abc", id.Find("code").TextContent);
    }

    // --- actor names ---

    private sealed class CountingResolver : IAdminActorResolver
    {
        public List<IReadOnlyCollection<AdminActorRef>> Calls { get; } = [];

        public AdminActorScope? LastScope { get; private set; }

        public Task<IReadOnlyDictionary<AdminActorRef, string>> ResolveAsync(IReadOnlyCollection<AdminActorRef> actors, AdminActorScope caller, CancellationToken cancellationToken = default)
        {
            Calls.Add(actors);
            LastScope = caller;
            return Task.FromResult<IReadOnlyDictionary<AdminActorRef, string>>(actors.Where(a => a.Id != "unknown").ToDictionary(a => a, a => "Name of " + a.Id));
        }
    }

    private CountingResolver UseResolver(params string[] allowed)
    {
        var resolver = new CountingResolver();
        var auth = new FakeAuthorization();
        foreach (var permission in allowed)
        {
            auth.Allowed.Add(permission);
        }

        Services.AddScoped(_ => new AdminActorDirectory(new AdminActorLookup(resolver, auth, AdminUserTypeCatalog.Build([AdminUserType.Create("customer", typeof(object), new AdminUserTypeOptions())]))));
        return resolver;
    }

    [Fact]
    public void The_actor_names_of_a_page_are_resolved_in_one_call_and_an_unknown_id_shows_the_short_id()
    {
        var resolver = UseResolver();
        var table = Render<AdminDataTable<Row>>(p => p
            .Add(x => x.Load, (r, t) => Task.FromResult(new AdminDataPage<Row> { Items = [new Row("unknown", "n", "n"), new Row("a-1", "n", "n"), new Row("a-2", "n", "n"), new Row("a-1", "n", "n")], TotalCount = 4 }))
            .Add(x => x.RowKey, r => Guid.NewGuid().ToString())
            .Add(x => x.Caption, "Audit")
            .Add(x => x.Columns, (RenderFragment)(b =>
            {
                b.OpenComponent<AdminColumn<Row>>(0);
                b.AddAttribute(1, "Title", "Actor");
                b.AddAttribute(2, "Cell", (RenderFragment<Row>)(row => c =>
                {
                    c.OpenComponent<AdminActorName>(0);
                    c.AddAttribute(1, "ActorId", row.Id);
                    c.CloseComponent();
                }));
                b.CloseComponent();
            })));

        table.WaitForAssertion(() => Assert.Contains("Name of a-1", table.Markup, StringComparison.Ordinal));
        var call = Assert.Single(resolver.Calls);
        Assert.Equal(["unknown", "a-1", "a-2"], call.Select(a => a.Id));
        Assert.Contains("unknown", table.FindAll(".adminkit-actor")[0].TextContent, StringComparison.Ordinal);
        Assert.Equal("Name of a-2", table.FindAll(".adminkit-actor")[2].TextContent);
        Assert.Equal("a-1", table.FindAll(".adminkit-actor")[1].GetAttribute("title"));
    }

    [Fact]
    public void An_actor_name_that_renders_after_the_table_loaded_resolves_without_a_page_change()
    {
        var resolver = UseResolver();
        var table = Render<AdminDataTable<Row>>(p => p
            .Add(x => x.Load, (r, t) => Task.FromResult(Rows(2, 2)))
            .Add(x => x.RowKey, r => r.Id)
            .Add(x => x.Caption, "Audit")
            .Add(x => x.Columns, Columns()));
        table.WaitForAssertion(() => Assert.Contains("Name 1", table.Markup, StringComparison.Ordinal));

        var late = Render<AdminActorName>(p => p.Add(x => x.ActorId, "late-1"));

        late.WaitForAssertion(() => Assert.Equal("Name of late-1", late.Find(".adminkit-actor").TextContent));
        Assert.Contains(resolver.Calls, c => c.Any(a => a.Id == "late-1"));
    }

    [Fact]
    public void A_page_size_above_the_maximum_is_not_offered()
    {
        var table = Render<AdminDataTable<Row>>(p => p
            .Add(x => x.Load, (r, t) => Task.FromResult(Rows(2, 2)))
            .Add(x => x.RowKey, r => r.Id)
            .Add(x => x.Caption, "Orders")
            .Add(x => x.PageSizes, [500, 25, 100, 25])
            .Add(x => x.Columns, Columns()));
        table.WaitForAssertion(() => Assert.Contains("Name 1", table.Markup, StringComparison.Ordinal));

        Assert.Equal((IEnumerable<int>)[25, 100], table.FindComponent<AdminPager>().Instance.PageSizes);
    }

    [Fact]
    public void A_retry_after_a_failed_page_change_loads_the_requested_page()
    {
        var seen = new List<AdminDataRequest>();
        var fail = false;
        var table = RenderTable((r, _) =>
        {
            seen.Add(r);
            return fail && r.Page == 2 ? Task.FromException<AdminDataPage<Row>>(new InvalidOperationException("x")) : Task.FromResult(Rows(2, 100));
        });
        table.WaitForAssertion(() => Assert.Contains("Name 1", table.Markup, StringComparison.Ordinal));
        fail = true;
        table.FindAll("button").First(b => b.GetAttribute("aria-label")?.Contains("next", StringComparison.OrdinalIgnoreCase) == true
            || b.GetAttribute("aria-label")?.Contains("Next", StringComparison.Ordinal) == true).Click();
        table.WaitForAssertion(() => Assert.Contains("adminkit-state", table.Markup, StringComparison.Ordinal));
        fail = false;

        table.FindAll("button").First(b => b.TextContent.Contains("again", StringComparison.OrdinalIgnoreCase)).Click();

        table.WaitForAssertion(() => Assert.Equal(2, seen[^1].Page));
    }

    [Fact]
    public void A_name_that_the_page_gives_is_used_and_nothing_is_resolved()
    {
        var resolver = UseResolver();

        var actor = Render<AdminActorName>(p => p.Add(x => x.ActorId, "0123456789").Add(x => x.Name, "Ada"));

        Assert.Equal("Ada", actor.Find(".adminkit-actor").TextContent);
        Assert.Equal("0123456789", actor.Find(".adminkit-actor").GetAttribute("title"));
        Assert.Empty(resolver.Calls);
    }

    [Fact]
    public async Task The_scope_has_only_the_user_read_permissions_that_the_admin_holds()
    {
        var resolver = new CountingResolver();
        var catalog = AdminUserTypeCatalog.Build([AdminUserType.Create("customer", typeof(object), new AdminUserTypeOptions())]);
        var allowed = new FakeAuthorization();
        allowed.Allowed.Add("users.customer.read");
        var denied = new FakeAuthorization();
        AdminActorRef[] actors = [new("u-1", "customer"), new("admin-1")];

        await new AdminActorLookup(resolver, allowed, catalog).ResolveAsync(actors, CancellationToken.None);
        Assert.Equal(["users.customer.read"], resolver.LastScope!.Permissions);

        await new AdminActorLookup(resolver, denied, catalog).ResolveAsync(actors, CancellationToken.None);
        Assert.Empty(resolver.LastScope!.Permissions);
        Assert.Equal(["users.customer.read"], allowed.Checks);
    }

    // --- format ---

    [Fact]
    public void Dates_show_in_the_admin_zone_with_the_offset_and_numbers_in_the_circuit_culture()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AdminKitOptions { TotpIssuer = "x", Dashboard = { TimeZone = "Europe/Kyiv" } });
        var format = new AdminFormat(new AdminDashboardTimeZone(options, Time));
        var moment = new DateTimeOffset(2026, 12, 4, 22, 30, 0, TimeSpan.Zero);
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("en-US");
            Assert.Equal("2026-12-05 00:30", format.DateTime(moment));
            Assert.Equal("2026-12-05", format.Date(moment));
            Assert.Equal("UTC+02:00", format.Offset(moment));
            Assert.Equal("1,234,567", AdminFormat.Number(1234567));
            Assert.Equal("1,234.50", AdminFormat.Number(1234.5m, 2));
            Assert.Equal("1.5 MB", AdminFormat.Bytes(1_572_864));
            Assert.Equal("0 B", AdminFormat.Bytes(-5));
            Assert.Equal("1,023 B", AdminFormat.Bytes(1023));

            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("uk-UA");
            Assert.Equal("1,5 MB", AdminFormat.Bytes(1_572_864));
            Assert.Equal("1234,50".Replace(",", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator), AdminFormat.Number(1234.5m, 2).Replace(" ", string.Empty, StringComparison.Ordinal));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = old;
        }
    }

    [Fact]
    public void No_public_member_of_the_data_kit_has_a_mudblazor_type()
    {
        var types = typeof(AdminDataTable<>).Assembly.GetExportedTypes().Where(t => t.Namespace is "AdminKit.Components" or "AdminKit" && t.Name.StartsWith("AdminData", StringComparison.Ordinal)
            || t.Name is "AdminPager" or "AdminStatusChip" or "AdminId" or "AdminActorName" or "AdminColumn`1" or "AdminFormat" or "IAdminActorResolver" or "AdminActorRef" or "AdminActorScope");
        var offenders = new List<string>();
        foreach (var type in types)
        {
            foreach (var member in type.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
            {
                var used = member switch
                {
                    System.Reflection.PropertyInfo p => [p.PropertyType],
                    System.Reflection.MethodInfo m => [m.ReturnType, .. m.GetParameters().Select(x => x.ParameterType)],
                    System.Reflection.FieldInfo f => [f.FieldType],
                    _ => Array.Empty<Type>(),
                };
                offenders.AddRange(used.Where(u => u.ToString().Contains("MudBlazor", StringComparison.Ordinal)).Select(u => $"{type.Name}.{member.Name}: {u}"));
            }
        }

        Assert.Empty(offenders);
    }
}
