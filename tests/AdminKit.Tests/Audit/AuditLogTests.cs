using System.Net;
using AdminKit.Audit;
using AdminKit.Modules;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Shell;
using AdminKit.Tests.Users;
using AdminKit.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Audit;

public sealed class AuditLogTests : ShellTestContext
{
    private static readonly DateTimeOffset At = new(2026, 12, 4, 11, 30, 5, TimeSpan.Zero);

    private readonly FakeAuditReader _reader = new();

    public AuditLogTests() => Services.AddSingleton<IAdminAuditReader>(_reader);

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void Reads_the_filters_from_the_query_string_into_the_request_and_the_form()
    {
        Navigation.NavigateTo("audit?from=2026-12-01T08:00&to=2026-12-02&actorKind=admin&actorId=a-1&module=roles&action=roles.update"
            + "&targetType=role&targetId=r-1&outcome=unknown&correlationId=c-1&ip=203.0.113.0/24");

        var page = Render<AuditLog>();

        var request = Assert.Single(_reader.Requests);
        Assert.Equal(
            new AdminAuditFilter
            {
                From = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
                To = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero), // a date-only "to" includes the whole day
                ActorKind = "admin",
                ActorId = "a-1",
                Module = "roles",
                Action = "roles.update",
                TargetType = "role",
                TargetId = "r-1",
                Outcome = "unknown",
                CorrelationId = "c-1",
                Ip = new AdminAuditIpFilter(IPAddress.Parse("203.0.113.0"), 24),
            },
            request.Filter);
        Assert.Equal((50, null, AdminAuditDirection.Older), (request.Size, request.Cursor, request.Direction));
        Assert.Equal("2026-12-01T08:00", page.Find(".adminkit-audit-from input").GetAttribute("value"));
        Assert.Equal("2026-12-02", page.Find(".adminkit-audit-to input").GetAttribute("value"));
        Assert.Equal("roles.update", page.Find(".adminkit-audit-action input").GetAttribute("value"));
        Assert.Equal("203.0.113.0/24", page.Find(".adminkit-audit-ip input").GetAttribute("value"));
        Assert.Empty(page.FindAll(".adminkit-audit-invalid"));
        Assert.NotNull(page.Find("details.adminkit-audit-more[open]"));
    }

    [Fact]
    public void The_time_filters_say_which_time_zone_they_use_and_use_it()
    {
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AdminKitOptions { Dashboard = { TimeZone = "Europe/Kyiv" } }));
        Navigation.NavigateTo("audit?from=2026-12-01T08:00");

        var page = Render<AuditLog>();

        Assert.Equal("Times use UTC+02:00.", page.Find(".adminkit-audit-from .mud-input-helper-text").TextContent.Trim());
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), _reader.Requests[0].Filter.From);
    }

    [Fact]
    public void Apply_writes_the_filters_to_the_query_string_and_drops_the_cursor_and_the_entry()
    {
        Navigation.NavigateTo("audit?before=1_2&entry=7&outcome=failed");
        var page = Render<AuditLog>();

        page.Find(".adminkit-audit-action input").Input("roles.update");
        page.Find(".adminkit-audit-target-id input").Input("r 1");
        page.Find("form.adminkit-audit-filters").Submit();

        Assert.Equal("http://localhost/audit?outcome=failed&action=roles.update&targetId=r%201", Navigation.Uri);
        page.WaitForAssertion(() => Assert.Equal(
            new AdminAuditFilter { Outcome = "failed", Action = "roles.update", TargetId = "r 1" },
            _reader.Requests[^1].Filter));
        Assert.Null(_reader.Requests[^1].Cursor);
    }

    [Fact]
    public void The_apply_button_submits_the_form_so_enter_applies_the_filters()
    {
        Navigation.NavigateTo("audit?outcome=failed");
        var page = Render<AuditLog>();

        Assert.Equal("submit", page.Find(".adminkit-audit-apply").GetAttribute("type"));
        Assert.Equal("http://localhost/audit", page.Find("[data-audit=clear]").GetAttribute("href"));
    }

    [Fact]
    public void Bad_filter_values_are_named_not_applied_and_stay_in_their_fields_with_an_error()
    {
        Navigation.NavigateTo("audit?from=yesterday&outcome=deleted&actorKind=robot&ip=example.com&action=roles.update");

        var page = Render<AuditLog>();

        Assert.Equal(
            "These filter values are not valid and are not applied: From, Actor kind, Outcome, IP address or network.",
            page.Find(".adminkit-audit-invalid").TextContent.Trim());
        Assert.Equal(new AdminAuditFilter { Action = "roles.update" }, _reader.Requests[0].Filter);
        Assert.Equal("example.com", page.Find(".adminkit-audit-ip input").GetAttribute("value"));
        Assert.Equal(4, page.FindAll(".mud-input-helper-text").Count(e => e.TextContent.Contains("This value is not valid", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("2026-12-02T12:30", "2026-12-02T12:31:00")]
    [InlineData("2026-12-02T12:30:15", "2026-12-02T12:30:16")]
    [InlineData("2026-12-02", "2026-12-03T00:00:00")]
    public void The_to_filter_is_the_exclusive_end_of_the_typed_minute_second_or_day(string to, string end)
    {
        Navigation.NavigateTo("audit?from=" + to + "&to=" + to);

        var page = Render<AuditLog>();

        var filter = _reader.Requests[0].Filter;
        Assert.Equal(DateTimeOffset.Parse(to + (to.Length == 10 ? "T00:00:00" : string.Empty) + "Z", System.Globalization.CultureInfo.InvariantCulture), filter.From);
        Assert.Equal(DateTimeOffset.Parse(end + "Z", System.Globalization.CultureInfo.InvariantCulture), filter.To);
        Assert.Equal(to, page.Find(".adminkit-audit-to input").GetAttribute("value"));
    }

    [Theory]
    [InlineData("entry=abc")]
    [InlineData("entry=-1")]
    [InlineData("entry=99999999999999999999")]
    public void An_entry_that_is_not_a_number_is_a_warning_and_is_ignored(string query)
    {
        Navigation.NavigateTo("audit?" + query);

        var page = Render<AuditLog>();

        Assert.Equal("These filter values are not valid and are not applied: Entry.", page.Find(".adminkit-audit-invalid").TextContent.Trim());
        Assert.Equal(50, _reader.Requests[0].Size);
        Assert.Empty(page.FindAll(".adminkit-audit-detail"));
    }

    [Fact]
    public void Lists_the_rows_with_the_actor_name_the_short_target_id_and_one_chip_style()
    {
        _reader.Page = new AdminAuditPage(
        [
            Item(3, "pending", "admin", "Ada", ip: IPAddress.Parse("203.0.113.7"), targetId: "0123456789abcdef"),
            Item(2, "unknown", "system", "system:cli"),
            Item(1, "succeeded", "anonymous", "anonymous", targetId: null),
            Item(4, "attempted"),
        ], null, null);

        var page = Render<AuditLog>();

        var rows = page.FindAll("[data-audit=table] tbody tr");
        Assert.Equal(4, rows.Count);
        Assert.Equal("Ada", rows[0].QuerySelector(".adminkit-actor")!.TextContent.Trim());
        Assert.Equal("a-1", rows[0].QuerySelector(".adminkit-actor")!.GetAttribute("title"));
        Assert.Equal("Admin", rows[0].QuerySelector(".adminkit-audit-actor-kind-text")!.TextContent.Trim());
        Assert.Equal("roles.update", rows[0].QuerySelector("code")!.TextContent.Trim());
        Assert.Equal("01234567", rows[0].QuerySelector(".adminkit-audit-target .adminkit-id-text")!.TextContent.Trim());
        Assert.Equal("0123456789abcdef", rows[0].QuerySelector(".adminkit-audit-target .adminkit-id-text")!.GetAttribute("title"));
        Assert.Equal("role", rows[2].QuerySelector(".adminkit-audit-target")!.TextContent.Trim());
        Assert.Equal("203.0.113.7", rows[0].QuerySelector("td[data-label=IP]")!.TextContent.Trim());
        Assert.Equal("2026-12-04 11:30", rows[0].QuerySelector("a")!.TextContent.Trim());
        Assert.Equal(["pending", "unknown", "succeeded", "attempted"], page.FindAll("[data-audit=table] .adminkit-audit-state").Select(b => b.ClassList.Single(c => c.StartsWith("adminkit-audit-state-", StringComparison.Ordinal))["adminkit-audit-state-".Length..]));
        Assert.All(page.FindAll("[data-audit=table] .adminkit-audit-state"), b => Assert.NotNull(b.QuerySelector("svg")));
        Assert.NotEqual(rows[0].QuerySelector(".adminkit-audit-state svg")!.InnerHtml, rows[3].QuerySelector(".adminkit-audit-state svg")!.InnerHtml);
        Assert.Equal("4 rows", page.Find(".adminkit-pager-range").TextContent.Trim());
        Assert.Equal("Entries from 2026-12-04 11:30 to 2026-12-04 11:30", page.Find(".adminkit-audit-range").TextContent.Trim());
    }

    [Fact]
    public void A_target_of_a_user_type_links_to_the_page_of_the_user()
    {
        var types = AdminUserTypeCatalog.Build([AdminUserType.Create("customer", typeof(object), new AdminUserTypeOptions())]);
        Services.AddSingleton(types);
        SignIn("users.customer.read");
        _reader.Page = new AdminAuditPage([Item(1, "succeeded", target: "customer", targetId: "c/1")], null, null);

        var page = Render<AuditLog>();

        Assert.Equal("users/customer/details?id=c%2F1", page.Find("a.adminkit-audit-target-link").GetAttribute("href"));
    }

    [Fact]
    public void Without_the_read_permission_of_the_user_type_the_target_is_text_and_not_a_link()
    {
        var types = AdminUserTypeCatalog.Build([AdminUserType.Create("customer", typeof(object), new AdminUserTypeOptions())]);
        Services.AddSingleton(types);
        SignIn("users.partner.read");
        _reader.Page = new AdminAuditPage([Item(1, "succeeded", target: "customer", targetId: "c/1")], null, null);

        var page = Render<AuditLog>();

        Assert.Empty(page.FindAll("a.adminkit-audit-target-link"));
        Assert.Equal("customer", page.Find(".adminkit-audit-target").TextContent.Trim()[..8]);
    }

    [Fact]
    public void Opening_a_row_keeps_the_filters_that_the_admin_typed_and_did_not_apply()
    {
        _reader.Page = new AdminAuditPage([Item(1, "succeeded")], null, null);
        var page = Render<AuditLog>();
        page.Find(".adminkit-audit-action input").Input("roles.update");

        Navigation.NavigateTo("audit?entry=1");

        page.WaitForAssertion(() => Assert.Equal("roles.update", page.Find(".adminkit-audit-action input").GetAttribute("value")));
    }

    private void SignIn(params string[] permissions)
    {
        Services.AddSingleton(UserShellContext.Registry());
        var admin = Guid.NewGuid();
        AdminState.Set(Principals.Admin(admin, true));
        Grants.Clear(admin);
        Grants.Custom(admin, permissions);
    }

    [Fact]
    public void Paging_goes_older_by_the_cursor_and_back_and_keeps_both_buttons()
    {
        var older = new AdminAuditCursor(At, 8);
        _reader.PageFor = request => request.Cursor is null
            ? new AdminAuditPage([Item(9, "failed")], null, older)
            : new AdminAuditPage([Item(7, "failed")], null, null);
        Navigation.NavigateTo("audit?outcome=failed");

        var page = Render<AuditLog>();

        Assert.True(page.Find(".adminkit-pager-previous").HasAttribute("disabled"));
        Assert.False(page.Find(".adminkit-pager-next").HasAttribute("disabled"));
        page.Find(".adminkit-pager-next").Click();

        page.WaitForAssertion(() => Assert.Equal((older, AdminAuditDirection.Older), (_reader.Requests[^1].Cursor, _reader.Requests[^1].Direction)));
        Assert.Equal("failed", _reader.Requests[^1].Filter.Outcome);
        Assert.True(page.Find(".adminkit-pager-next").HasAttribute("disabled"));
        Assert.False(page.Find(".adminkit-pager-previous").HasAttribute("disabled"));
        page.Find(".adminkit-pager-previous").Click();

        page.WaitForAssertion(() => Assert.Null(_reader.Requests[^1].Cursor));
    }

    [Fact]
    public async Task The_page_size_comes_from_the_pager_and_applies_at_once()
    {
        _reader.Page = new AdminAuditPage([Item(9, "failed")], null, null);
        var page = Render<AuditLog>();
        Assert.Empty(page.FindAll(".adminkit-audit-filters .adminkit-audit-size"));

        await page.InvokeAsync(() => page.FindComponents<MudBlazor.MudSelect<int>>().Single().Instance.ValueChanged.InvokeAsync(100));

        page.WaitForAssertion(() => Assert.Equal(100, _reader.Requests[^1].Size));
    }

    [Fact]
    public void A_store_failure_shows_the_error_state_with_a_reference_and_retry_loads_again()
    {
        _reader.ListThrows = new InvalidOperationException("db is down");

        var page = Render<AuditLog>();

        var error = page.Find(".adminkit-state-error");
        Assert.NotNull(error.QuerySelector(".adminkit-state-reference"));
        Assert.DoesNotContain("db is down", page.Markup, StringComparison.Ordinal);

        _reader.ListThrows = null;
        _reader.Page = new AdminAuditPage([Item(1, "succeeded")], null, null);
        page.Find(".adminkit-state-error button").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-audit=table] tbody tr")));
    }

    [Fact]
    public void Without_rows_the_page_says_so()
    {
        var page = Render<AuditLog>();

        Assert.Equal("No entries match the filters.", page.Find(".adminkit-state-empty").TextContent.Trim());
    }

    [Fact]
    public void A_click_on_the_time_opens_the_entry_and_the_open_row_is_marked()
    {
        _reader.Page = new AdminAuditPage([Item(9, "failed"), Item(8, "failed")], null, null);
        Navigation.NavigateTo("audit?outcome=failed&entry=9");

        var page = Render<AuditLog>();

        var links = page.FindAll("[data-audit=table] tbody tr a");
        Assert.Equal("http://localhost/audit?outcome=failed&entry=9", links[0].GetAttribute("href"));
        Assert.Equal("true", links[0].GetAttribute("aria-current"));
        Assert.Null(links[1].GetAttribute("aria-current"));
        Assert.Equal("Open the entry of 2026-12-04 11:30", links[0].GetAttribute("aria-label"));
    }

    [Fact]
    public void The_detail_shows_before_and_after_as_text_with_the_redacted_values_and_a_copy_button()
    {
        _reader.Details[5] = new AdminAuditDetail(
            Item(5, "succeeded"),
            "roles",
            "<b>bold</b> reason",
            "corr-1",
            "{\n  \"name\": \"<script>alert(1)</script>\",\n  \"token\": \"***\"\n}",
            "{\n  \"name\": \"Support\",\n  \"token\": \"***\"\n}",
            ["name"],
            AttemptId: 4,
            ResultId: null);
        Navigation.NavigateTo("audit?entry=5");

        var page = Render<AuditLog>();

        Assert.Equal("Entry 5", page.Find(".adminkit-audit-detail h2").TextContent.Trim());
        Assert.Equal("region", page.Find(".adminkit-audit-detail").GetAttribute("role"));
        Assert.Equal("-1", page.Find(".adminkit-audit-detail").GetAttribute("tabindex"));
        var before = page.Find(".adminkit-audit-before");
        Assert.Contains("\"name\": \"<script>alert(1)</script>\"", before.TextContent, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", before.InnerHtml, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-audit-detail script"));
        Assert.Contains("\"token\": \"***\"", page.Find(".adminkit-audit-after").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-audit-reason b"));
        Assert.Equal("<b>bold</b> reason", page.Find(".adminkit-audit-reason").TextContent.Trim());
        Assert.Equal(["name"], page.FindAll(".adminkit-audit-changed-key").Select(c => c.TextContent.Trim()));
        Assert.Equal("http://localhost/audit?entry=4", page.Find("a[data-audit=attempt]").GetAttribute("href"));
        Assert.Equal("Attempt entry #4", page.Find("a[data-audit=attempt]").TextContent.Trim());
        Assert.Empty(page.FindAll("[data-audit=result]"));
        Assert.Equal("http://localhost/audit", page.Find("a[data-audit=close]").GetAttribute("href"));
        Assert.Empty(page.FindAll(".adminkit-audit-unknown-help"));
        Assert.All(page.FindAll(".adminkit-audit-fields th"), th => Assert.Equal("row", th.GetAttribute("scope")));
        Assert.Equal("2026-12-04 11:30:05 UTC", page.Find(".adminkit-audit-fields time").GetAttribute("title"));
        Assert.NotNull(page.Find(".adminkit-audit-copy-before"));
        Assert.NotNull(page.Find(".adminkit-audit-copy-after"));
    }

    [Fact]
    public void A_changed_key_of_a_user_target_shows_the_label_of_its_field()
    {
        var options = new AdminUserTypeOptions();
        options.Fields.Add(new AdminUserField { Key = "plan", Label = "Plan", Kind = AdminUserFieldKind.Text });
        Services.AddSingleton(AdminUserTypeCatalog.Build([AdminUserType.Create("customer", typeof(object), options)]));
        Services.AddSingleton(sp => new AdminUserValues(sp.GetRequiredService<AdminModuleStrings>(), sp.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<AdminKitStrings>>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<AdminUserValues>.Instance));
        _reader.Details[5] = new AdminAuditDetail(Item(5, "succeeded", target: "customer", targetId: "c-1"), "users", null, "corr-1", null, null, ["plan", "other"], null, null);
        Navigation.NavigateTo("audit?entry=5");

        var page = Render<AuditLog>();

        Assert.Equal(["Plan", "other"], page.FindAll(".adminkit-audit-changed-key").Select(c => c.TextContent.Trim()));
    }

    [Fact]
    public void The_detail_of_an_unknown_attempt_explains_it_and_links_no_result()
    {
        _reader.Details[6] = new AdminAuditDetail(Item(6, "unknown"), "orders", null, "corr-2", null, null, [], null, null);
        Navigation.NavigateTo("audit?entry=6");

        var page = Render<AuditLog>();

        Assert.Equal("Unknown", page.Find(".adminkit-audit-detail .adminkit-audit-state").TextContent.Trim());
        Assert.Equal(
            "The call was started, but no result was recorded. It may or may not have happened.",
            page.Find(".adminkit-audit-unknown-help").TextContent.Trim());
        Assert.Equal("None", page.Find(".adminkit-audit-before").TextContent.Trim());
        Assert.Equal("None", page.Find(".adminkit-audit-reason").TextContent.Trim());
        Assert.Empty(page.FindAll(".adminkit-audit-changed"));
        Assert.Empty(page.FindAll(".adminkit-audit-copy-before"));
    }

    [Fact]
    public void An_attempt_links_its_result()
    {
        _reader.Details[7] = new AdminAuditDetail(Item(7, "attempted"), "orders", null, "corr-3", null, null, [], null, ResultId: 8);
        Navigation.NavigateTo("audit?entry=7");

        var page = Render<AuditLog>();

        Assert.Equal("http://localhost/audit?entry=8", page.Find("a[data-audit=result]").GetAttribute("href"));
    }

    [Fact]
    public void A_missing_entry_says_so()
    {
        Navigation.NavigateTo("audit?entry=404");

        var page = Render<AuditLog>();

        Assert.Equal("The entry does not exist. The retention can have deleted it.", page.Find(".adminkit-audit-not-found").TextContent.Trim());
    }

    [Fact]
    public void A_failed_read_of_the_entry_shows_an_error_with_retry_and_the_list_still_loads()
    {
        _reader.GetThrows = new InvalidOperationException("db is down");
        _reader.Page = new AdminAuditPage([Item(1, "succeeded")], null, null);
        Navigation.NavigateTo("audit?entry=5");

        var page = Render<AuditLog>();

        Assert.NotNull(page.Find(".adminkit-audit-detail-error .adminkit-state-error"));
        Assert.Single(page.FindAll("[data-audit=table] tbody tr"));

        _reader.GetThrows = null;
        _reader.Details[5] = new AdminAuditDetail(Item(5, "succeeded"), "roles", null, "corr-1", null, null, [], null, null);
        page.Find(".adminkit-audit-detail-error button").Click();

        page.WaitForAssertion(() => Assert.NotNull(page.Find(".adminkit-audit-fields")));
    }

    [Fact]
    public void The_via_query_value_filters_and_selects_the_option()
    {
        Navigation.NavigateTo("audit?via=mcp");

        var page = Render<AuditLog>();

        Assert.Equal("mcp", Assert.Single(_reader.Requests).Filter.Via);
        Assert.Empty(page.FindAll(".adminkit-audit-invalid"));
        Assert.Contains("via MCP", page.Find(".adminkit-audit-via").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_via_value_is_a_warning_and_no_filter()
    {
        Navigation.NavigateTo("audit?via=carrier-pigeon");

        var page = Render<AuditLog>();

        Assert.Null(Assert.Single(_reader.Requests).Filter.Via);
        Assert.NotNull(page.Find(".adminkit-audit-invalid"));
    }

    [Fact]
    public void A_row_that_came_over_mcp_shows_the_badge_and_a_ui_row_does_not()
    {
        _reader.Page = new AdminAuditPage([Item(1, "succeeded", via: "mcp"), Item(2, "succeeded")], null, null);

        var page = Render<AuditLog>();

        var badge = Assert.Single(page.FindAll(".adminkit-audit-via-badge"));
        Assert.Equal("mcp", badge.GetAttribute("data-via"));
        Assert.Contains("via MCP", badge.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_detail_of_an_mcp_entry_shows_the_via_row_and_a_ui_entry_has_none()
    {
        _reader.Details[5] = new AdminAuditDetail(Item(5, "succeeded", via: "mcp"), "roles", null, "corr-1", null, null, [], null, null);
        _reader.Details[6] = new AdminAuditDetail(Item(6, "succeeded"), "roles", null, "corr-1", null, null, [], null, null);

        Navigation.NavigateTo("audit?entry=5");
        var mcp = Render<AuditLog>();
        Assert.Contains("via MCP", mcp.Find(".adminkit-audit-via-row").TextContent, StringComparison.Ordinal);

        Navigation.NavigateTo("audit?entry=6");
        var ui = Render<AuditLog>();
        Assert.Empty(ui.FindAll(".adminkit-audit-via-row"));
    }

    private static AdminAuditListItem Item(long id, string state, string kind = "admin", string name = "Ada", string? targetId = "r-1", IPAddress? ip = null, string target = "role", string? via = null) =>
        new(id, At, kind, kind == "admin" ? "a-1" : name, name, "roles.update", target, targetId, state, ip, via);

    private sealed class FakeAuditReader : IAdminAuditReader
    {
        public List<AdminAuditPageRequest> Requests { get; } = [];

        public AdminAuditPage Page { get; set; } = new([], null, null);

        public Dictionary<long, AdminAuditDetail> Details { get; } = [];

        public Exception? ListThrows { get; set; }

        public Exception? GetThrows { get; set; }

        public Func<AdminAuditPageRequest, AdminAuditPage>? PageFor { get; set; }

        public Task<AdminAuditPage> ListAsync(AdminAuditPageRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return ListThrows is { } ex ? Task.FromException<AdminAuditPage>(ex) : Task.FromResult(PageFor?.Invoke(request) ?? Page);
        }

        public Task<AdminAuditDetail?> GetAsync(long id, CancellationToken cancellationToken = default) =>
            GetThrows is { } ex ? Task.FromException<AdminAuditDetail?>(ex) : Task.FromResult(Details.GetValueOrDefault(id));
    }
}
