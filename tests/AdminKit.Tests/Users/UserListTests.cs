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
        Assert.Equal(["Display name", "Email", "Status", "Created", "Plan", "Verified", "Website"], page.FindAll(".adminkit-users thead th").Select(th => th.TextContent.Trim()));
        Assert.Equal(["Pro", "Yes"], page.FindAll("tr.adminkit-user-row")[0].QuerySelectorAll("td[data-field]").Take(2).Select(td => td.TextContent.Trim()));
        Assert.Equal(2, page.FindAll("tr.adminkit-user-row").Count);
    }

    [Fact]
    public void The_query_string_gives_the_status_the_boolean_and_choice_filters_the_sort_and_the_page()
    {
        Navigation.NavigateTo("users/customer?status=blocked&f.plan=pro&f.verified=false&sort=plan&dir=desc&page=3&size=50");

        Render("customer");

        var query = LastQuery;
        Assert.True(query.Blocked);
        Assert.Equal("pro", query.Filters["plan"]);
        Assert.Equal(false, query.Filters["verified"]);
        Assert.Equal("plan", query.SortBy);
        Assert.True(query.SortDescending);
        Assert.Equal(2, query.PageIndex);
        Assert.Equal(50, query.PageSize);
        Assert.Null(query.Search);
    }

    [Fact]
    public void Query_string_values_that_do_not_fit_the_type_are_ignored_and_text_filters_never_come_from_the_url()
    {
        Navigation.NavigateTo("users/customer?status=gone&f.plan=gold&f.note=ada&f.website=x&f.verified=1&sort=website&dir=desc&page=-2&size=7&search=ada");

        Render("customer");

        var query = LastQuery;
        Assert.Null(query.Blocked);
        Assert.Empty(query.Filters);
        Assert.Null(query.SortBy);
        Assert.False(query.SortDescending);
        Assert.Equal(0, query.PageIndex);
        Assert.Equal(25, query.PageSize);
        Assert.Null(query.Search);
    }

    [Fact]
    public void The_search_waits_for_the_debounce_goes_to_the_store_trimmed_and_never_into_the_url()
    {
        Navigation.NavigateTo("users/customer?status=active&page=2");
        var page = Render("customer");

        page.Find(".adminkit-users-search input").Input("  ada@example.com ");
        Time.Advance(TimeSpan.FromMilliseconds(299));
        Assert.Single(UserService.Searches);

        Time.Advance(TimeSpan.FromMilliseconds(1));
        page.WaitForAssertion(() => Assert.Equal("ada@example.com", LastQuery.Search));
        Assert.Equal(0, LastQuery.PageIndex);
        Assert.False(LastQuery.Blocked);
        Assert.Equal("http://localhost/users/customer?status=active", Navigation.Uri);
        Assert.DoesNotContain("ada", Navigation.Uri, StringComparison.OrdinalIgnoreCase);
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
    public async Task A_choice_filter_and_the_status_go_into_the_url_and_reset_the_page()
    {
        Navigation.NavigateTo("users/customer?page=4");
        var page = Render("customer");

        await page.InvokeAsync(() => Select(page, "adminkit-users-filter").ValueChanged.InvokeAsync("pro"));
        await page.InvokeAsync(() => Select(page, "adminkit-users-status").ValueChanged.InvokeAsync("blocked"));

        Assert.Equal("http://localhost/users/customer?status=blocked&f.plan=pro", Navigation.Uri);
        Assert.Equal("pro", LastQuery.Filters["plan"]);
        Assert.True(LastQuery.Blocked);
        Assert.Equal(0, LastQuery.PageIndex);
    }

    [Fact]
    public void A_click_on_a_sortable_column_sorts_and_a_second_click_reverses()
    {
        UserService.List = (_, _) => Page(1);
        var page = Render("customer");

        page.Find(".adminkit-users-sort[data-sort=created_at]").Click();
        Assert.Equal("http://localhost/users/customer?sort=created_at", Navigation.Uri);
        Assert.Equal("created_at", LastQuery.SortBy);

        page.Find(".adminkit-users-sort[data-sort=created_at]").Click();
        Assert.Equal("http://localhost/users/customer?sort=created_at&dir=desc", Navigation.Uri);
        Assert.True(LastQuery.SortDescending);

        Assert.Single(page.FindAll(".adminkit-users-sort[data-sort=plan]"));
        Assert.Empty(page.FindAll(".adminkit-users-sort[data-sort=verified]"));
    }

    [Fact]
    public void With_a_total_the_page_shows_page_numbers_and_next_goes_to_the_next_page()
    {
        UserService.List = (_, q) => Page(25, total: 60);
        var page = Render("customer");

        Assert.Equal("Page 1 of 3 (60 users)", page.Find(".adminkit-users-page").TextContent.Trim());
        Assert.True(page.Find(".adminkit-users-previous").HasAttribute("disabled"));

        page.Find(".adminkit-users-next").Click();

        Assert.Equal("http://localhost/users/customer?page=2", Navigation.Uri);
        Assert.Equal(1, LastQuery.PageIndex);
        Assert.False(page.Find(".adminkit-users-previous").HasAttribute("disabled"));
    }

    [Fact]
    public void Without_a_total_the_page_uses_has_more()
    {
        UserService.List = (_, q) => new AdminUserList { Items = Page(25).Items, HasMore = q.PageIndex == 0 };
        var page = Render("customer");

        Assert.Equal("Page 1", page.Find(".adminkit-users-page").TextContent.Trim());
        page.Find(".adminkit-users-next").Click();

        Assert.Equal("Page 2", page.Find(".adminkit-users-page").TextContent.Trim());
        Assert.True(page.Find(".adminkit-users-next").HasAttribute("disabled"));
    }

    [Fact]
    public void A_list_without_users_says_so()
    {
        var page = Render("customer");

        Assert.Equal("No users match.", page.Find(".adminkit-users-empty").TextContent.Trim());
        Assert.Empty(page.FindAll(".adminkit-users"));
    }

    [Theory]
    [InlineData(true, "The user store did not answer in time.")]
    [InlineData(false, "The users could not be loaded. The error is in the server log.")]
    public void A_store_error_shows_a_text_and_retry_loads_again(bool timedOut, string text)
    {
        UserService.Throw = new AdminUserStoreException("customer", "search", timedOut);
        var page = Render("customer");

        Assert.StartsWith(text, page.Find(".adminkit-users-error").TextContent.Trim(), StringComparison.Ordinal);

        UserService.Throw = null;
        UserService.List = (_, _) => Page(1);
        page.Find(".adminkit-users-retry").Click();

        Assert.Single(page.FindAll("tr.adminkit-user-row"));
        Assert.Empty(page.FindAll(".adminkit-users-error"));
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
        Assert.Equal("noopener noreferrer nofollow", link.GetAttribute("rel"));
        Assert.Equal("javascript:alert(1)", page.FindAll("tr.adminkit-user-row")[1].QuerySelector("td[data-field=website]")!.TextContent.Trim());
        Assert.DoesNotContain("<script>", page.Markup, StringComparison.Ordinal);
        Assert.Equal(
            ["users/customer/details?id=c-1", "users/customer/details?id=c%2F2%2Bx", "users/customer/details?id=c%203"],
            page.FindAll("a.adminkit-user-link").Select(a => a.GetAttribute("href")));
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
