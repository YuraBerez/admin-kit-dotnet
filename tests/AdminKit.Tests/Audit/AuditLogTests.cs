using System.Net;
using AdminKit.Audit;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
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
            + "&targetType=role&targetId=r-1&outcome=unknown&correlationId=c-1&ip=203.0.113.0/24&size=25");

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
        Assert.Equal((25, null, AdminAuditDirection.Older), (request.Size, request.Cursor, request.Direction));
        Assert.Equal("2026-12-01T08:00", page.Find(".adminkit-audit-from input").GetAttribute("value"));
        Assert.Equal("2026-12-02", page.Find(".adminkit-audit-to input").GetAttribute("value"));
        Assert.Equal("roles.update", page.Find(".adminkit-audit-action input").GetAttribute("value"));
        Assert.Equal("203.0.113.0/24", page.Find(".adminkit-audit-ip input").GetAttribute("value"));
        Assert.Empty(page.FindAll(".adminkit-audit-invalid"));
    }

    [Fact]
    public void Apply_writes_the_filters_to_the_query_string_and_drops_the_cursor_and_the_entry()
    {
        Navigation.NavigateTo("audit?before=1_2&entry=7&outcome=failed");
        var page = Render<AuditLog>();

        page.Find(".adminkit-audit-action input").Change("roles.update");
        page.Find(".adminkit-audit-target-id input").Change("r 1");
        page.Find(".adminkit-audit-apply").Click();

        Assert.Equal("http://localhost/audit?outcome=failed&action=roles.update&targetId=r%201", Navigation.Uri);
        page.WaitForAssertion(() => Assert.Equal(
            new AdminAuditFilter { Outcome = "failed", Action = "roles.update", TargetId = "r 1" },
            _reader.Requests[^1].Filter));
        Assert.Null(_reader.Requests[^1].Cursor);
    }

    [Fact]
    public void Bad_filter_values_are_named_and_not_applied()
    {
        Navigation.NavigateTo("audit?from=yesterday&outcome=deleted&actorKind=robot&ip=example.com&size=7&action=roles.update");

        var page = Render<AuditLog>();

        Assert.Equal(
            "These filter values are not valid and are not applied: From (UTC), Actor kind, Outcome, IP address or network, Rows per page.",
            page.Find(".adminkit-audit-invalid").TextContent.Trim());
        Assert.Equal(new AdminAuditFilter { Action = "roles.update" }, _reader.Requests[0].Filter);
        Assert.Equal(50, _reader.Requests[0].Size);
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
    [InlineData("entry=abc", "Entry")]
    [InlineData("entry=-1", "Entry")]
    [InlineData("entry=99999999999999999999", "Entry")]
    [InlineData("size=many", "Rows per page")]
    [InlineData("size=1.5", "Rows per page")]
    public void A_size_or_entry_that_is_not_a_number_is_a_warning_and_is_ignored(string query, string name)
    {
        Navigation.NavigateTo("audit?" + query);

        var page = Render<AuditLog>();

        Assert.Equal($"These filter values are not valid and are not applied: {name}.", page.Find(".adminkit-audit-invalid").TextContent.Trim());
        Assert.Equal(50, _reader.Requests[0].Size);
        Assert.Empty(page.FindAll(".adminkit-audit-detail"));
    }

    [Fact]
    public void Lists_the_rows_with_actor_and_state_badges()
    {
        _reader.Page = new AdminAuditPage(
        [
            Item(3, "pending", "admin", "Ada", ip: IPAddress.Parse("203.0.113.7")),
            Item(2, "unknown", "system", "system:cli"),
            Item(1, "succeeded", "anonymous", "anonymous", targetId: null),
        ], null, null);

        var page = Render<AuditLog>();

        var rows = page.FindAll(".adminkit-audit-row").Select(r => r.QuerySelectorAll("td").Select(c => c.TextContent.Trim()).ToArray()).ToList();
        Assert.Equal(
            [
                ["2026-12-04 11:30:05", "Ada Admin", "roles.update", "role: r-1", "Pending", "203.0.113.7"],
                ["2026-12-04 11:30:05", "system:cli System", "roles.update", "role: r-1", "Unknown", ""],
                ["2026-12-04 11:30:05", "anonymous Anonymous", "roles.update", "role", "Succeeded", ""],
            ],
            rows);
        Assert.Equal(["pending", "unknown", "succeeded"], page.FindAll(".adminkit-audit-state").Select(b => b.ClassList.Single(c => c.StartsWith("adminkit-audit-state-", StringComparison.Ordinal))["adminkit-audit-state-".Length..]));
        Assert.Empty(page.FindAll(".adminkit-audit-paging"));
    }

    [Fact]
    public void The_keyset_links_keep_the_filters_and_carry_the_edge_cursors()
    {
        _reader.Page = new AdminAuditPage([Item(9, "failed"), Item(8, "failed")], new AdminAuditCursor(At, 9), new AdminAuditCursor(At, 8));
        Navigation.NavigateTo("audit?outcome=failed&entry=4");

        var page = Render<AuditLog>();

        var cursor9 = new AdminAuditCursor(At, 9).Format();
        var cursor8 = new AdminAuditCursor(At, 8).Format();
        Assert.Equal($"http://localhost/audit?outcome=failed&after={cursor9}", page.Find("a.adminkit-audit-newer").GetAttribute("href"));
        Assert.Equal($"http://localhost/audit?outcome=failed&before={cursor8}", page.Find("a.adminkit-audit-older").GetAttribute("href"));
        Assert.Equal("http://localhost/audit?outcome=failed&entry=9", page.FindAll(".adminkit-audit-row a")[0].GetAttribute("href"));
    }

    [Fact]
    public void The_after_cursor_asks_for_the_newer_page_and_before_for_the_older_page()
    {
        Navigation.NavigateTo("audit?after=" + new AdminAuditCursor(At, 5).Format());
        Render<AuditLog>();
        Navigation.NavigateTo("audit?before=" + new AdminAuditCursor(At, 4).Format());

        Assert.Equal(
            [(new AdminAuditCursor(At, 5), AdminAuditDirection.Newer), (new AdminAuditCursor(At, 4), AdminAuditDirection.Older)],
            _reader.Requests.Select(r => (r.Cursor, r.Direction)));
    }

    [Fact]
    public void Without_rows_the_page_says_so()
    {
        var page = Render<AuditLog>();

        Assert.Equal("No entries match the filters.", page.Find(".adminkit-audit-empty").TextContent.Trim());
    }

    [Fact]
    public void The_detail_shows_before_and_after_as_text_with_the_redacted_values()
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
        var before = page.Find(".adminkit-audit-before");
        Assert.Contains("\"name\": \"<script>alert(1)</script>\"", before.TextContent, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", before.InnerHtml, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-audit-detail script"));
        Assert.Contains("\"token\": \"***\"", page.Find(".adminkit-audit-after").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-audit-reason b"));
        Assert.Equal("<b>bold</b> reason", page.Find(".adminkit-audit-reason").TextContent.Trim());
        Assert.Equal(["name"], page.FindAll(".adminkit-audit-changed-key").Select(c => c.TextContent.Trim()));
        Assert.Equal("http://localhost/audit?entry=4", page.Find("a.adminkit-audit-attempt-link").GetAttribute("href"));
        Assert.Equal("Attempt entry #4", page.Find("a.adminkit-audit-attempt-link").TextContent.Trim());
        Assert.Empty(page.FindAll(".adminkit-audit-result-link"));
        Assert.Equal("http://localhost/audit", page.Find("a.adminkit-audit-close").GetAttribute("href"));
        Assert.Empty(page.FindAll(".adminkit-audit-unknown-help"));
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
    }

    [Fact]
    public void An_attempt_links_its_result()
    {
        _reader.Details[7] = new AdminAuditDetail(Item(7, "attempted"), "orders", null, "corr-3", null, null, [], null, ResultId: 8);
        Navigation.NavigateTo("audit?entry=7");

        var page = Render<AuditLog>();

        Assert.Equal("http://localhost/audit?entry=8", page.Find("a.adminkit-audit-result-link").GetAttribute("href"));
    }

    [Fact]
    public void A_missing_entry_says_so()
    {
        Navigation.NavigateTo("audit?entry=404");

        var page = Render<AuditLog>();

        Assert.Equal("The entry does not exist. The retention can have deleted it.", page.Find(".adminkit-audit-not-found").TextContent.Trim());
    }

    private static AdminAuditListItem Item(long id, string state, string kind = "admin", string name = "Ada", string? targetId = "r-1", IPAddress? ip = null) =>
        new(id, At, kind, kind == "admin" ? "a-1" : name, name, "roles.update", "role", targetId, state, ip);

    private sealed class FakeAuditReader : IAdminAuditReader
    {
        public List<AdminAuditPageRequest> Requests { get; } = [];

        public AdminAuditPage Page { get; set; } = new([], null, null);

        public Dictionary<long, AdminAuditDetail> Details { get; } = [];

        public Task<AdminAuditPage> ListAsync(AdminAuditPageRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Page);
        }

        public Task<AdminAuditDetail?> GetAsync(long id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Details.GetValueOrDefault(id));
    }
}
