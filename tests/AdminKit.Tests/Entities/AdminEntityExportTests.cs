using System.Linq.Expressions;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.Security;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.Tests.Entities;

/// <summary>The CSV writer (RFC 4180, CSV injection by cell origin) and the single-use export tickets.</summary>
public sealed class AdminEntityCsvTests
{
    private static AdminEntityMember Member<T>(Expression<Func<ShopItem, T>> getter) => new("m", "M", getter, AdminEntityExpressions.MemberPath(getter));

    [Theory]
    [InlineData("=HYPERLINK(\"http://example.com\")", "'=HYPERLINK(\"http://example.com\")")]
    [InlineData("+1", "'+1")]
    [InlineData("-2", "'-2")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tcmd", "'\tcmd")]
    [InlineData("\rcmd", "'\rcmd")]
    [InlineData("\0=1+1", "'\0=1+1")]
    [InlineData("\uFF1D1+1", "'\uFF1D1+1")]
    [InlineData("\uFF0B1", "'\uFF0B1")]
    [InlineData("\uFF0D1", "'\uFF0D1")]
    [InlineData("\uFF20SUM(A1)", "'\uFF20SUM(A1)")]
    [InlineData("a;\uFF1Db", "a;'\uFF1Db")]
    [InlineData("Desk lamp", "Desk lamp")]
    [InlineData("a=b", "a=b")]
    [InlineData("", "")]
    [InlineData("x;=1+1", "x;'=1+1")]
    [InlineData("a,+1;-2", "a,'+1;'-2")]
    [InlineData("a;@b,\tc", "a;'@b,'\tc")]
    [InlineData("=a;=b", "'=a;'=b")]
    [InlineData("a; =b", "a; =b")]
    [InlineData("a;b", "a;b")]
    public void A_text_cell_that_starts_like_a_formula_gets_a_leading_quote(string text, string expected) =>
        Assert.Equal(expected, AdminEntityCsv.Cell(Member(p => p.Name), text));

    [Fact]
    public void Values_that_AdminKit_formats_are_never_changed_and_other_text_gets_the_rule_by_origin()
    {
        var price = Member(p => p.Price);

        Assert.Equal("-12.5", AdminEntityCsv.Cell(price, -12.5m));
        Assert.Equal("-3", AdminEntityCsv.Cell(Member(p => p.Id), -3));
        Assert.Equal("-1.5", AdminEntityCsv.Cell(price, -1.5d));
        Assert.Equal("2026-12-04T11:00:00Z", AdminEntityCsv.Cell(Member(p => p.UpdatedAt), new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(1))));
        Assert.Equal("2026-12-04T10:30:15.5Z", AdminEntityCsv.Cell(Member(p => p.DeletedAt), new DateTime(2026, 12, 4, 10, 30, 15, 500, DateTimeKind.Utc)));
        Assert.Equal("2026-12-04T10:30:00", AdminEntityCsv.Cell(Member(p => p.DeletedAt), new DateTime(2026, 12, 4, 10, 30, 0, DateTimeKind.Unspecified)));
        Assert.Equal("-12.500000, -1.000000", AdminEntityCsv.Cell(Member(p => p.Name), new AdminLatLng(-12.5, -1)));
        Assert.Equal("\"-12.500000, -1.000000\"", AdminEntityCsv.Line([Member(p => p.Name)], [new AdminLatLng(-12.5, -1)]));
        Assert.Equal("true", AdminEntityCsv.Cell(Member(p => p.Name), true));
        Assert.Equal(string.Empty, AdminEntityCsv.Cell(price, null));

        // Text of the host or a user: a computed string, an enum name, JSON text.
        Assert.Equal("'-5", AdminEntityCsv.Cell(Member(p => p.Name), "-5"));
        Assert.Equal("Active", AdminEntityCsv.Cell(Member(p => p.Status), ShopStatus.Active));
        Assert.Equal("'-1", AdminEntityCsv.Cell(Member(p => p.Document), JsonDocument.Parse("-1")));
        Assert.Equal("'-1", AdminEntityCsv.Cell(Member(p => p.Document), JsonDocument.Parse("-1").RootElement));
        Assert.Equal("'=Acme", AdminEntityCsv.Cell(Member(p => p.Id), new AdminEntityDisplay(7, "=Acme")));
        Assert.Equal("-7", AdminEntityCsv.Cell(Member(p => p.Id), new AdminEntityDisplay(-7, null)));
        Assert.Equal("'-x", AdminEntityCsv.Cell(Member(p => p.Name), new AdminEntityDisplay("-x", null)));
        Assert.Equal("'=cmd", AdminEntityCsv.Cell(new AdminEntityMember("c", "C", (Expression<Func<ShopItem, string>>)(p => p.Name + "x"), null), "=cmd"));
    }

    [Fact]
    public void Fields_with_a_comma_a_quote_or_a_line_break_are_quoted()
    {
        Assert.Equal("plain", AdminEntityCsv.Field("plain"));
        Assert.Equal("\"a,b\"", AdminEntityCsv.Field("a,b"));
        Assert.Equal("\"say \"\"hi\"\"\"", AdminEntityCsv.Field("say \"hi\""));
        Assert.Equal("\"two\nlines\"", AdminEntityCsv.Field("two\nlines"));
        Assert.Equal("\"a;b\"", AdminEntityCsv.Field("a;b"));
        Assert.Equal("\"x;'=1+1\"", AdminEntityCsv.Field(AdminEntityCsv.Text("x;=1+1")));
        Assert.Equal("\"'\rcmd\"", AdminEntityCsv.Field(AdminEntityCsv.Text("\rcmd")));
    }

    [Fact]
    public async Task The_file_has_a_bom_a_safe_header_crlf_lines_and_stops_at_the_limit()
    {
        IReadOnlyList<AdminEntityMember> columns = [Member(p => p.Name), Member(p => p.Price)];
        using var output = new MemoryStream();

        var result = await AdminEntityCsv.WriteAsync(output, ["Name", "=Price"], columns, Rows([["Lamp, small", -2m], ["=1+1", 3m], ["Extra", 4m]]), max: 2, default);

        Assert.Equal(new AdminEntityExportResult(2, Truncated: true), result);
        var bytes = output.ToArray();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("Name,'=Price\r\n\"Lamp, small\",-2\r\n'=1+1,3\r\n", Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public async Task A_result_under_the_limit_is_not_truncated()
    {
        using var output = new MemoryStream();

        var result = await AdminEntityCsv.WriteAsync(output, ["Name"], [Member(p => p.Name)], Rows([["a"]]), max: 1, default);

        Assert.Equal(new AdminEntityExportResult(1, Truncated: false), result);
    }

    [Fact]
    public async Task The_audit_shape_has_counts_and_keys_but_no_filter_value_and_no_search_text()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name).Search();
            e.Column(p => p.Status).Filter();
            e.Column(p => p.Secret).Sensitive();
        });
        var entity = kit.Catalog.Find("item")!;
        var query = new AdminEntityQuery { Search = "lamp-search", Filters = new Dictionary<string, AdminEntityFilterValue> { ["status"] = new(ShopStatus.Active) } };

        var shape = AdminEntityCsv.AuditShape(entity, query, new AdminEntityExportResult(7, Truncated: true));

        var json = JsonSerializer.Serialize(shape);
        Assert.Equal("""{"rows":7,"columns":["name","status"],"filters":["status"],"truncated":true}""", json);
        Assert.Equal(["name", "status"], entity.ExportColumns.Select(c => c.Key));
    }

    private static async IAsyncEnumerable<IReadOnlyList<object?>> Rows(IEnumerable<object?[]> rows)
    {
        foreach (var row in rows)
        {
            await Task.Yield();
            yield return row;
        }
    }
}

public sealed class AdminEntityExportTicketTests
{
    private static readonly Guid AdminId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void A_ticket_is_random_single_use_and_carries_the_query()
    {
        var tickets = new AdminEntityExportTickets(_time);
        var query = new AdminEntityQuery { Search = "lamp" };

        var token = tickets.Create("item", Session(), query)!;
        var other = tickets.Create("item", Session(), query)!;

        Assert.Equal(43, token.Length);
        Assert.NotEqual(token, other);
        Assert.Same(query, tickets.Take(token, "item", Session())!.Query);
        Assert.Null(tickets.Take(token, "item", Session()));
    }

    [Fact]
    public void A_ticket_expires_after_sixty_seconds()
    {
        var tickets = new AdminEntityExportTickets(_time);
        var late = tickets.Create("item", Session(), new AdminEntityQuery())!;
        var inTime = tickets.Create("item", Session(), new AdminEntityQuery())!;

        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.NotNull(tickets.Take(inTime, "item", Session()));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(tickets.Take(late, "item", Session()));
    }

    [Fact]
    public void A_ticket_of_another_admin_stamp_or_entity_is_refused_and_used_up()
    {
        var tickets = new AdminEntityExportTickets(_time);
        var query = new AdminEntityQuery();
        var forOther = tickets.Create("item", Session(), query)!;
        var forStamp = tickets.Create("item", Session(), query)!;
        var forEntity = tickets.Create("item", Session(), query)!;

        Assert.Null(tickets.Take(forOther, "item", Session(Guid.NewGuid())));
        Assert.Null(tickets.Take(forStamp, "item", Session(stamp: "rotated")));
        Assert.Null(tickets.Take(forEntity, "order", Session()));
        Assert.Null(tickets.Take(forOther, "item", Session()));
        Assert.Null(tickets.Take(forStamp, "item", Session()));
        Assert.Null(tickets.Take(forEntity, "item", Session()));
        Assert.Null(tickets.Take(null, "item", Session()));
        Assert.Null(tickets.Take(new string('a', 101), "item", Session()));
    }

    [Fact]
    public void A_principal_without_an_admin_id_or_stamp_gets_no_ticket()
    {
        var tickets = new AdminEntityExportTickets(_time);

        Assert.Null(tickets.Create("item", new ClaimsPrincipal(new ClaimsIdentity()), new AdminEntityQuery()));
        Assert.Null(tickets.Create("item", new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, AdminId.ToString())], AdminKitAuthentication.Scheme)), new AdminEntityQuery()));
    }

    [Fact]
    public void The_store_keeps_at_most_its_capacity_and_drops_the_oldest()
    {
        var tickets = new AdminEntityExportTickets(_time);
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = tickets.Create("item", Session(firstId), new AdminEntityQuery())!;
        _time.Advance(TimeSpan.FromMilliseconds(1));
        var second = tickets.Create("item", Session(secondId), new AdminEntityQuery())!;
        for (var i = 2; i < AdminEntityExportTickets.Capacity + 1; i++)
        {
            tickets.Create("item", Session(Guid.NewGuid()), new AdminEntityQuery());
        }

        Assert.Null(tickets.Take(first, "item", Session(firstId)));
        Assert.NotNull(tickets.Take(second, "item", Session(secondId)));
    }

    [Fact]
    public void One_admin_keeps_at_most_the_per_admin_limit_and_loses_their_own_oldest_ticket()
    {
        var tickets = new AdminEntityExportTickets(_time);
        var own = new List<string>();
        for (var i = 0; i < AdminEntityExportTickets.PerAdminCapacity + 1; i++)
        {
            own.Add(tickets.Create("item", Session(), new AdminEntityQuery())!);
            _time.Advance(TimeSpan.FromMilliseconds(1));
        }

        Assert.Null(tickets.Take(own[0], "item", Session()));
        Assert.All(own.Skip(1), t => Assert.NotNull(tickets.Take(t, "item", Session())));
    }

    [Fact]
    public void A_flood_of_one_admin_leaves_the_ticket_of_another_admin_valid()
    {
        var tickets = new AdminEntityExportTickets(_time);
        var otherId = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
        var victim = tickets.Create("item", Session(otherId), new AdminEntityQuery())!;
        for (var i = 0; i < AdminEntityExportTickets.Capacity * 2; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(1));
            tickets.Create("item", Session(), new AdminEntityQuery());
        }

        Assert.NotNull(tickets.Take(victim, "item", Session(otherId)));
    }

    private static ClaimsPrincipal Session(Guid? id = null, string stamp = "stamp-1") =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, (id ?? AdminId).ToString()), new Claim(AdminClaims.Stamp, stamp)], AdminKitAuthentication.Scheme));
}
