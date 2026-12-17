using AdminKit.Shell;
using AdminKit.TestModule;
using AdminKit.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Tests.Users;

public sealed class UserListTests : UserShellContext
{
    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private AdminUserQuery LastQuery => UserService.Searches[^1].Query;

    [Fact]
    public void The_columns_come_from_the_fields_shown_in_the_list()
    {
        UserService.List = (_, _) => Page(2);

        var page = Render("customer");

        Assert.Equal("Customers", page.Find("h1").TextContent.Trim());
        Assert.Equal(["Display name", "Email", "Status", "Created", "Plan", "Verified", "Website"], page.FindAll("[data-users=list] thead th").Select(th => HeaderText(th.TextContent)));
        Assert.Equal(["Pro", "Yes"], page.FindAll("[data-users=list] tbody tr")[0].QuerySelectorAll("td").Skip(3).Take(2).Select(td => td.TextContent.Trim()));
        Assert.Equal(2, page.FindAll("[data-users=list] tbody tr").Count);
        Assert.Equal("th", page.FindAll("[data-users=list] tbody tr")[0].Children[0].LocalName);
    }

    [Fact]
    public void The_query_string_gives_the_status_and_the_boolean_and_choice_filters_and_the_table_gives_the_rest()
    {
        Navigation.NavigateTo("users/customer?status=blocked&f.plan=pro&f.verified=false&sort=plan&dir=desc&page=3&size=50");

        Render("customer");

        var query = LastQuery;
        Assert.True(query.Blocked);
        Assert.Equal("pro", query.Filters["plan"]);
        Assert.Equal(false, query.Filters["verified"]);

        // The sort, the page and the page size belong to the table (ADR-0018), not to the URL.
        Assert.Null(query.SortBy);
        Assert.Equal(0, query.PageIndex);
        Assert.Equal(25, query.PageSize);
        Assert.Null(query.Search);
    }

    [Fact]
    public void Query_string_values_that_do_not_fit_the_type_are_ignored_and_text_filters_never_come_from_the_url()
    {
        Navigation.NavigateTo("users/customer?status=gone&f.plan=gold&f.note=ada&f.website=x&f.verified=1&search=ada");

        Render("customer");

        var query = LastQuery;
        Assert.Null(query.Blocked);
        Assert.Empty(query.Filters);
        Assert.Null(query.Search);
    }

    [Fact]
    public void The_search_waits_for_the_debounce_goes_to_the_store_trimmed_and_never_into_the_url()
    {
        Navigation.NavigateTo("users/customer?status=active");
        var page = Render("customer");
        var searches = UserService.Searches.Count;

        page.Find(".adminkit-users-search input").Input("  ada@example.com ");
        Time.Advance(TimeSpan.FromMilliseconds(299));
        Assert.Equal(searches, UserService.Searches.Count);

        Time.Advance(TimeSpan.FromMilliseconds(1));
        page.WaitForAssertion(() => Assert.Equal("ada@example.com", LastQuery.Search));
        Assert.Equal(0, LastQuery.PageIndex);
        Assert.False(LastQuery.Blocked);
        Assert.Equal("http://localhost/users/customer?status=active", Navigation.Uri);
        Assert.DoesNotContain("ada", Navigation.Uri, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_search_has_an_icon_and_says_what_it_searches()
    {
        var page = Render("customer");

        Assert.Equal("Searches the name and the email", page.Find(".adminkit-users-search .mud-input-helper-text").TextContent.Trim());
        Assert.NotEmpty(page.FindAll(".adminkit-users-search svg"));
    }

    [Fact]
    public void A_text_filter_goes_to_the_store_and_never_into_the_url()
    {
        var page = Render("customer");

        page.Find("input[data-filter=note]").Input("vip customer");
        Time.Advance(TimeSpan.FromMilliseconds(300));

        page.WaitForAssertion(() => Assert.Equal("vip customer", LastQuery.Filters["note"]));
        Assert.DoesNotContain("vip", Navigation.Uri, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_choice_filter_and_the_status_go_into_the_url_and_start_again_on_the_first_page()
    {
        var page = Render("customer");

        await page.InvokeAsync(() => Select(page, "adminkit-users-filter").ValueChanged.InvokeAsync("pro"));
        await page.InvokeAsync(() => Select(page, "adminkit-users-status").ValueChanged.InvokeAsync("blocked"));

        Assert.Equal("http://localhost/users/customer?status=blocked&f.plan=pro", Navigation.Uri);
        page.WaitForAssertion(() =>
        {
            Assert.Equal("pro", LastQuery.Filters["plan"]);
            Assert.True(LastQuery.Blocked);
            Assert.Equal(0, LastQuery.PageIndex);
        });
    }

    [Fact]
    public void The_filter_count_and_clear_filters_show_only_with_a_filter_and_clear_resets_everything()
    {
        Navigation.NavigateTo("users/customer?status=blocked&f.plan=pro");
        var page = Render("customer");
        page.Find(".adminkit-users-search input").Input("ada");
        Time.Advance(TimeSpan.FromMilliseconds(300));

        page.WaitForAssertion(() => Assert.Equal("Active filters: 3", page.Find(".adminkit-users-filter-count").TextContent.Trim()));

        // The search request must have reached the store before the click: a request that starts after the clear
        // would be the last query and hide the reset.
        page.WaitForAssertion(() => Assert.Equal("ada", LastQuery.Search));

        // MudButton runs the click handler after Click returns (the first click is not lost): wait for the URL, no second click.
        page.Find("[data-users-clear]").Click();
        page.WaitForAssertion(() => Assert.Equal("http://localhost/users/customer", Navigation.Uri));
        page.WaitForAssertion(() =>
        {
            Assert.Null(LastQuery.Search);
            Assert.Null(LastQuery.Blocked);
            Assert.Empty(LastQuery.Filters);
        });
        Assert.Empty(page.FindAll(".adminkit-users-active-filters"));
    }

    [Fact]
    public void A_click_on_a_sortable_header_sorts_a_second_click_reverses_and_a_third_clears()
    {
        UserService.List = (_, _) => Page(1);
        var page = Render("customer");

        Assert.Equal(["Display name", "Email", "Created", "Plan"], SortHeaders(page));
        page.FindAll("[data-users=list] .adminkit-sort")[2].Click();
        page.WaitForAssertion(() => Assert.Equal("created_at", LastQuery.SortBy));
        Assert.Equal("ascending", page.FindAll("[data-users=list] thead th")[3].GetAttribute("aria-sort"));

        page.FindAll("[data-users=list] .adminkit-sort")[2].Click();
        page.WaitForAssertion(() => Assert.True(LastQuery.SortDescending));
        Assert.Equal("descending", page.FindAll("[data-users=list] thead th")[3].GetAttribute("aria-sort"));

        page.FindAll("[data-users=list] .adminkit-sort")[2].Click();
        page.WaitForAssertion(() => Assert.Null(LastQuery.SortBy));
    }

    [Fact]
    public void With_a_total_the_pager_shows_the_range_and_next_goes_to_the_next_page()
    {
        UserService.List = (_, q) => Page(25, total: 60);
        var page = Render("customer");

        Assert.Equal("1-25 of 60", page.Find(".adminkit-pager-range").TextContent.Trim());
        Assert.True(page.Find(".adminkit-pager-previous").HasAttribute("disabled"));
        Assert.NotNull(page.Find("nav.adminkit-pager[aria-label]"));

        page.Find(".adminkit-pager-next").Click();

        page.WaitForAssertion(() => Assert.Equal(1, LastQuery.PageIndex));
        Assert.False(page.Find(".adminkit-pager-previous").HasAttribute("disabled"));
    }

    [Fact]
    public void Without_a_total_the_pager_uses_has_more_and_keeps_the_old_rows_while_the_next_page_loads()
    {
        UserService.List = (_, q) => new AdminUserList { Items = Page(25).Items, HasMore = q.PageIndex == 0 };
        var page = Render("customer");

        Assert.Equal("25 rows", page.Find(".adminkit-pager-range").TextContent.Trim());
        page.Find(".adminkit-pager-next").Click();

        page.WaitForAssertion(() => Assert.Equal(1, LastQuery.PageIndex));
        Assert.True(page.Find(".adminkit-pager-next").HasAttribute("disabled"));
        Assert.Equal(25, page.FindAll("[data-users=list] tbody tr").Count);
    }

    [Fact]
    public void A_list_without_users_says_so_and_a_filtered_list_says_that_no_user_matches()
    {
        var page = Render("customer");

        Assert.Equal("No users match.", page.Find(".adminkit-state-empty").TextContent.Trim());
        Assert.Empty(page.FindAll("[data-users=list] table"));

        Navigation.NavigateTo("users/customer?status=blocked");
        page.WaitForAssertion(() => Assert.StartsWith("No user matches the filters.", page.Find(".adminkit-state-empty").TextContent.Trim(), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_store_error_shows_the_error_state_with_a_reference_and_retry_loads_again(bool timedOut)
    {
        UserService.Throw = new AdminUserStoreException("customer", "search", timedOut);
        var page = Render("customer");

        var error = page.Find(".adminkit-state-error");
        Assert.NotNull(error.QuerySelector(".adminkit-state-reference"));
        Assert.DoesNotContain("customer", error.TextContent, StringComparison.Ordinal);

        UserService.Throw = null;
        UserService.List = (_, _) => Page(1);
        page.Find(".adminkit-state-error button").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-users=list] tbody tr")));
        Assert.Empty(page.FindAll(".adminkit-state-error"));
    }

    [Fact]
    public void A_url_field_is_a_link_only_for_a_safe_scheme_and_the_name_links_to_the_details_with_the_encoded_id()
    {
        UserService.List = (_, _) => new AdminUserList
        {
            Items =
            [
                User("c-1", "https://example.com/ada"),
                User("c/2+x", "javascript:alert(1)"),
                User("c 3", "data:text/html,<script>alert(1)</script>"),
            ],
            TotalCount = 3,
        };

        var page = Render("customer");

        var link = Assert.Single(page.FindAll("a.adminkit-user-url"));
        Assert.Equal("https://example.com/ada", link.GetAttribute("href"));
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Equal("noopener noreferrer nofollow", link.GetAttribute("rel"));
        Assert.Equal("javascript:alert(1)", page.FindAll("[data-users=list] tbody tr")[1].QuerySelector("td[data-label=Website]")!.TextContent.Trim());
        Assert.DoesNotContain("<script>", page.Markup, StringComparison.Ordinal);
        Assert.Equal(
            ["users/customer/details?id=c-1", "users/customer/details?id=c%2F2%2Bx", "users/customer/details?id=c%203"],
            page.FindAll("a.adminkit-user-link").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_user_without_a_name_shows_the_email_or_the_id_as_the_link_text()
    {
        UserService.List = (_, _) => new AdminUserList
        {
            Items = [new() { Id = "c-1", DisplayName = " ", Email = "ada@example.com" }, new() { Id = "c-2", DisplayName = string.Empty }],
            TotalCount = 2,
        };

        var page = Render("customer");

        Assert.Equal(["ada@example.com", "c-2"], page.FindAll("a.adminkit-user-link").Select(a => a.TextContent.Trim()));
    }

    [Fact]
    public void The_status_has_an_icon_and_a_text_and_the_created_time_follows_the_admin_format_with_the_offset_in_a_tooltip()
    {
        UserService.List = (_, _) => new AdminUserList
        {
            Items =
            [
                new() { Id = "c-1", DisplayName = "Ada", CreatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) },
                new() { Id = "c-2", DisplayName = "Bob", IsBlocked = true },
            ],
            TotalCount = 2,
        };

        var page = Render("customer");

        var rows = page.FindAll("[data-users=list] tbody tr");
        Assert.NotNull(rows[0].QuerySelector(".adminkit-user-active .adminkit-status-success svg"));
        Assert.Equal("Active", rows[0].QuerySelector(".adminkit-user-active")!.TextContent.Trim());
        Assert.NotNull(rows[1].QuerySelector(".adminkit-user-blocked .adminkit-status-error svg"));
        Assert.Equal("2026-01-02 03:04", rows[0].QuerySelector("td[data-label=Created]")!.TextContent.Trim());
        Assert.Equal("UTC+00:00", rows[0].QuerySelector("td[data-label=Created] span")!.GetAttribute("title"));
        Assert.Equal("—", rows[1].QuerySelector("td[data-label=Created]")!.TextContent.Trim());
    }

    [Fact]
    public void Back_and_forward_read_the_query_string_again()
    {
        var page = Render("customer");

        Navigation.NavigateTo("users/customer?status=active");

        page.WaitForAssertion(() => Assert.False(LastQuery.Blocked));
        Assert.Equal(2, UserService.Searches.Count);
    }

    [Fact]
    public void Another_type_clears_the_search_and_reads_that_type()
    {
        var page = Render("customer");
        page.Find(".adminkit-users-search input").Input("ada");
        Time.Advance(TimeSpan.FromMilliseconds(300));
        page.WaitForAssertion(() => Assert.Equal("ada", LastQuery.Search));

        Navigation.NavigateTo("users/partner");
        page.Render(p => p.Add(c => c.Type, "partner"));

        Assert.Equal("partner", UserService.Searches[^1].Type);
        Assert.Null(LastQuery.Search);
        Assert.Equal("Partners", page.Find("h1").TextContent.Trim());
    }

    [Fact]
    public void An_unknown_type_renders_nothing_and_reads_no_user()
    {
        var page = Render("Customer");

        Assert.Empty(page.FindAll("h1"));
        Assert.Empty(UserService.Searches);
    }

    private IRenderedComponent<UserList> Render(string type)
    {
        Render<MudPopoverProvider>();
        return Render<UserList>(p => p.Add(c => c.Type, type));
    }

    private static string HeaderText(string text) => text.Replace("↕", string.Empty, StringComparison.Ordinal).Replace("↑", string.Empty, StringComparison.Ordinal).Replace("↓", string.Empty, StringComparison.Ordinal).Trim();

    private static List<string> SortHeaders(IRenderedComponent<UserList> page) =>
        [.. page.FindAll("[data-users=list] thead th").Where(th => th.QuerySelector(".adminkit-sort") is not null).Select(th => HeaderText(th.TextContent))];

    private static MudSelect<string> Select(IRenderedComponent<UserList> page, string cssClass) =>
        page.FindComponents<MudSelect<string>>().First(s => s.Instance.Class == cssClass).Instance;

    private static AdminUserSummary User(string id, string website) =>
        new() { Id = id, DisplayName = "User " + id, Values = new Dictionary<string, object?> { ["website"] = website } };

    private static AdminUserList Page(int count, long? total = null) => new()
    {
        Items = [.. Enumerable.Range(1, count).Select(i => new AdminUserSummary
        {
            Id = "u-" + i,
            DisplayName = "User " + i,
            Email = $"user{i}@example.com",
            Values = new Dictionary<string, object?> { ["plan"] = "pro", ["verified"] = true },
        })],
        TotalCount = total ?? count,
    };
}
