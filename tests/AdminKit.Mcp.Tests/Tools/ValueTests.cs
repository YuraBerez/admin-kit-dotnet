using System.Text.Json;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tools;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>The schemas, the strict reader, the value conversions and the version codec of the read tools.</summary>
public sealed class ValueTests
{
    private static readonly Lazy<(ServiceProvider Provider, AdminEntityCatalog Catalog, McpEntityExposure Exposure)> World = new(() =>
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ShopDb>(o => o.UseSqlite("Data Source=unused.db"));
        services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddShop().AddStore().AddMcp(Store.Options);
        var provider = services.BuildServiceProvider();
        return (provider, provider.GetRequiredService<AdminEntityCatalog>(), provider.GetRequiredService<McpEntityExposure>());
    });

    private static AdminEntity Orders => World.Value.Catalog.Find("orders")!;

    private static AdminEntityMember Column(string key) => Orders.Column(key)!;

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public static TheoryData<string, IReadOnlyList<string>> Schemas() => new()
    {
        { EntityReadTools.EmptySchema, EntityReadTools.NoKeys },
        { EntityReadTools.DescribeSchema, EntityReadTools.DescribeKeys },
        { EntityReadTools.SearchSchema, EntityReadTools.SearchKeys },
        { EntityReadTools.GetSchema, EntityReadTools.GetKeys },
    };

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Each_schema_and_its_reader_have_the_same_keys_and_refuse_unknown_keys(string schema, IReadOnlyList<string> keys)
    {
        var root = EntityReadTools.Schema(schema);

        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(keys.Order(StringComparer.Ordinal), root.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var refusal = Assert.Throws<AdminMcpRefusal>(() => McpArguments.Read(new Dictionary<string, JsonElement> { ["other"] = Json("1") }, keys));
        Assert.Equal("other", refusal.Argument);
    }

    [Fact]
    public void The_bounds_of_the_search_schema_are_the_reader_constants()
    {
        var properties = EntityReadTools.Schema(EntityReadTools.SearchSchema).GetProperty("properties");

        Assert.Equal(AdminMcpRows.MaxPageSize, properties.GetProperty("page_size").GetProperty("maximum").GetInt32());
        Assert.Equal(EntityReadTools.DefaultPageSize, properties.GetProperty("page_size").GetProperty("default").GetInt32());
        Assert.Equal(AdminEntityService.MaxPageIndex, properties.GetProperty("page").GetProperty("maximum").GetInt32());
        Assert.Equal(McpArguments.MaxText, properties.GetProperty("search").GetProperty("maxLength").GetInt32());
        Assert.Equal(McpFilterArgument.MaxFilters, properties.GetProperty("filters").GetProperty("maxProperties").GetInt32());
        Assert.Equal(McpArguments.EntityPattern, properties.GetProperty("entity").GetProperty("pattern").GetString());
        Assert.Equal(McpArguments.MemberPattern, properties.GetProperty("sort_by").GetProperty("pattern").GetString());
        Assert.Equal(McpArguments.MaxText, EntityReadTools.Schema(EntityReadTools.GetSchema).GetProperty("properties").GetProperty("id").GetProperty("maxLength").GetInt32());
    }

    [Fact]
    public void An_odd_key_is_not_echoed_and_null_arguments_are_an_empty_object()
    {
        var odd = Assert.Throws<AdminMcpRefusal>(() => McpArguments.Read(new Dictionary<string, JsonElement> { ["<script>"] = Json("1") }, EntityReadTools.SearchKeys));
        var empty = McpArguments.Read(null, EntityReadTools.SearchKeys);

        Assert.Null(odd.Argument);
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, odd.Code);
        Assert.Null(empty.String("search"));
        Assert.Equal(20, empty.Int("page_size", 1, 50, 20));
        Assert.Throws<AdminMcpRefusal>(() => empty.EntityKey());
    }

    [Fact]
    public void The_reader_refuses_wrong_types_and_long_text()
    {
        var args = McpArguments.Read(
            new Dictionary<string, JsonElement> { ["search"] = Json($"\"{new string('x', 201)}\""), ["page"] = Json("1.5"), ["deleted"] = Json("1"), ["filters"] = Json("[]"), ["sort_by"] = Json("\"A\"") },
            EntityReadTools.SearchKeys);

        Assert.Equal("search", Assert.Throws<AdminMcpRefusal>(() => args.String("search")).Argument);
        Assert.Equal("page", Assert.Throws<AdminMcpRefusal>(() => args.Int("page", 0, 10, 0)).Argument);
        Assert.Equal("deleted", Assert.Throws<AdminMcpRefusal>(() => args.Bool("deleted")).Argument);
        Assert.Equal("filters", Assert.Throws<AdminMcpRefusal>(() => args.Object("filters")).Argument);
        Assert.Equal("sort_by", Assert.Throws<AdminMcpRefusal>(() => args.MemberKey("sort_by")).Argument);
    }

    [Theory]
    [InlineData("""{"x":{"value":1,"value":2}}""", "filters.x.value")]
    [InlineData("""{"x":{"value":[1]}}""", "filters.x.value")]
    [InlineData("""{"x":{"min":true}}""", "filters.x.min")]
    [InlineData("""{"x":{"other":1}}""", "filters.x")]
    [InlineData("""{"X":{"value":1}}""", "filters")]
    [InlineData("""{"x":1}""", "filters.x")]
    public void The_filter_shape_is_strict(string filters, string argument)
    {
        Assert.Equal(argument, Assert.Throws<AdminMcpRefusal>(() => McpFilterArgument.Read(Json(filters))).Argument);
    }

    [Fact]
    public void Numbers_convert_to_the_exact_column_type_and_refuse_fractions_and_text()
    {
        var total = Column("total");

        Assert.Equal(12.5, McpValues.FromJson(total, Json("12.5"), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(total, Json("\"12\""), "p"));
        Assert.Equal(OrderStatus.Paid, McpValues.FromJson(Column("status"), Json("\"Paid\""), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(Column("status"), Json("\"paid\""), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(Column("status"), Json("\"1\""), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(Column("status"), Json("\"New, Paid\""), "p"));
        Assert.Equal(true, McpValues.FromJson(Column("paid"), Json("true"), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(Column("paid"), Json("\"true\""), "p"));
        Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000001"), McpValues.FromJson(Column("code"), Json("\"00000000-0000-0000-0000-000000000001\""), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(Column("code"), Json("\"{00000000-0000-0000-0000-000000000001}\""), "p"));
        Assert.Equal("A-1", McpValues.FromJson(Column("number"), Json("\" A-1 \""), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(Column("number"), Json("\"  \""), "p"));
    }

    [Fact]
    public void Integer_types_refuse_fractions_and_values_out_of_range()
    {
        var quantity = World.Value.Catalog.Find("lines")!.Column("quantity")!;

        Assert.Equal(3, McpValues.FromJson(quantity, Json("3"), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(quantity, Json("3.5"), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(quantity, Json("3000000000"), "p"));
    }

    [Fact]
    public void Dates_and_times_need_an_offset_and_a_date_only_bound_is_the_start_or_the_end_of_the_UTC_day()
    {
        var placed = Column("placed_at");

        var utc = (DateTime)McpValues.FromJson(placed, Json("\"2026-12-30T12:15:00+02:00\""), "p");
        Assert.Equal(new DateTime(2026, 12, 30, 10, 15, 0, DateTimeKind.Utc), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Equal(new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc), McpValues.FromJson(placed, Json("\"2026-12-30\""), "p"));
        Assert.Equal(new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc).AddTicks(-1), McpValues.FromJson(placed, Json("\"2026-12-30\""), "p", upper: true));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(placed, Json("\"2026-12-30T10:15:00\""), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(placed, Json("\"30.12.2026\""), "p"));
    }

    [Fact]
    public void A_date_time_offset_column_gets_offset_zero_and_a_local_timestamp_kind_unspecified()
    {
        var archived = World.Value.Catalog.Find("archived")!;
        var member = new AdminEntityMember("at", "At", (System.Linq.Expressions.Expression<Func<Archived, DateTimeOffset?>>)(a => a.DeletedAt), null);
        var local = new AdminEntityMember("t", "T", (System.Linq.Expressions.Expression<Func<Order, DateTime>>)(o => o.PlacedAt), null) { LocalTimestamp = true };

        Assert.Equal(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), McpValues.FromJson(member, Json("\"2026-12-30T10:00:00Z\""), "p"));
        Assert.Equal(DateTimeKind.Unspecified, ((DateTime)McpValues.FromJson(local, Json("\"2026-12-30T10:00:00Z\""), "p")).Kind);
        Assert.NotNull(archived);
    }

    [Fact]
    public void Dates_and_times_of_day_have_their_formats()
    {
        var dayMember = new AdminEntityMember("day", "Day", (System.Linq.Expressions.Expression<Func<Order, DateOnly>>)(o => o.Day), null);
        var atMember = new AdminEntityMember("at", "At", (System.Linq.Expressions.Expression<Func<Order, TimeOnly>>)(o => o.At), null);

        Assert.Equal(new DateOnly(2026, 12, 30), McpValues.FromJson(dayMember, Json("\"2026-12-30\""), "p"));
        Assert.Equal(new TimeOnly(9, 15), McpValues.FromJson(atMember, Json("\"09:15\""), "p"));
        Assert.Equal(new TimeOnly(9, 15, 30), McpValues.FromJson(atMember, Json("\"09:15:30\""), "p"));
        Assert.Throws<AdminMcpRefusal>(() => McpValues.FromJson(atMember, Json("\"9:15\""), "p"));
    }

    [Fact]
    public void Output_values_have_the_JSON_formats_masks_and_cuts()
    {
        static string? Out(object? value, int cap = 200, bool list = true, bool json = false) =>
            McpValues.ToJson(value, cap, list, out _, out _, json)?.ToJsonString();

        Assert.Null(Out(null));
        Assert.Equal("\"***\"", Out(AdminEntityValues.Masked));
        Assert.True(McpValues.ToJson(AdminEntityValues.Masked, 200, true, out var masked, out _) is not null && masked);
        Assert.Equal("\"Paid\"", Out(OrderStatus.Paid));
        Assert.Equal("7", Out((OrderStatus)7));
        Assert.Equal("\"2026-12-30T10:15:00Z\"", Out(new DateTime(2026, 12, 30, 10, 15, 0, DateTimeKind.Utc)));
        Assert.Equal("\"2026-12-30T10:15:00.5Z\"", Out(new DateTime(2026, 12, 30, 10, 15, 0, 500, DateTimeKind.Utc)));
        Assert.Equal("\"2026-12-30T08:15:00Z\"", Out(new DateTimeOffset(2026, 12, 30, 10, 15, 0, TimeSpan.FromHours(2))));
        Assert.Equal("\"2026-12-30\"", Out(new DateOnly(2026, 12, 30)));
        Assert.Equal("\"09:05:00\"", Out(new TimeOnly(9, 5)));
        Assert.Equal("{\"lat\":1.5,\"lng\":-2}", Out(new AdminLatLng(1.5, -2)));
        Assert.Equal("12.5", Out(12.5m));
        Assert.Equal("\"NaN\"", Out(double.NaN));
        Assert.Equal("true", Out(true));
        Assert.Equal("{\"a\":1}", Out("{\"a\":1}", json: true));
        Assert.Null(McpValues.ToJson("{\"a\":\"" + new string('x', 300) + "\"}", 200, list: true, out _, out var cut, json: true));
        Assert.True(cut);
        Assert.Equal(200, McpValues.ToJson(new string('x', 300), 200, true, out _, out var textCut)!.GetValue<string>().Length);
        Assert.True(textCut);
        Assert.Equal("{\"key\":1,\"text\":null,\"hidden\":true}", Out(new AdminEntityDisplay(1, "Ada", Hidden: true)));
        Assert.Equal("{\"key\":1,\"text\":null,\"hidden\":false}", Out(new AdminEntityDisplay(1, null)));
        Assert.Equal("{\"key\":1,\"text\":\"Ada\",\"hidden\":false}", Out(new AdminEntityDisplay(1, "Ada")));
        Assert.Equal("\"not json\"", Out("not json", json: true));
        Assert.Equal("{\"b\":2}", Out(JsonDocument.Parse("{\"b\":2}"), list: false));
    }

    [Fact]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        var text = new string('x', 199) + "\U0001F600";

        Assert.Equal(199, McpValues.Cut(text, 200, out var truncated).Length);
        Assert.True(truncated);
    }

    [Fact]
    public void The_version_round_trips_each_type_in_order()
    {
        var at = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
        object?[] values = [7u, -3, 9L, Guid.Parse("00000000-0000-0000-0000-000000000042"), at, new DateTimeOffset(at), new byte[] { 1, 2, 3 }, null];

        var text = McpVersion.Encode(values)!;

        Assert.StartsWith(McpVersion.Prefix, text, StringComparison.Ordinal);
        Assert.DoesNotContain("=", text, StringComparison.Ordinal);
        Assert.DoesNotContain("+", text, StringComparison.Ordinal);
        Assert.True(McpVersion.TryDecode(text, values.Length, out var back));
        Assert.Equal(values[..6], back.Take(6));
        Assert.Equal([1, 2, 3], (byte[])back[6]!);
        Assert.Null(back[7]);
    }

    [Fact]
    public void The_version_is_null_without_tokens_or_with_another_type_and_the_decoder_refuses_bad_text()
    {
        var good = McpVersion.Encode([1, 2])!;

        Assert.Null(McpVersion.Encode(null));
        Assert.Null(McpVersion.Encode([]));
        Assert.Null(McpVersion.Encode(["text"]));
        Assert.False(McpVersion.TryDecode(good, 1, out _));
        Assert.False(McpVersion.TryDecode("v2." + good[3..], 2, out _));
        Assert.False(McpVersion.TryDecode("v1.!!!", 2, out _));
        Assert.False(McpVersion.TryDecode("v1.", 0, out _));
        Assert.False(McpVersion.TryDecode(null, 0, out _));
        Assert.False(McpVersion.TryDecode(McpVersion.Prefix + Convert.ToBase64String([9]).TrimEnd('='), 1, out _));
        Assert.False(McpVersion.TryDecode(McpVersion.Prefix + Convert.ToBase64String([1, 0]).TrimEnd('='), 1, out _));
        Assert.False(McpVersion.TryDecode(McpVersion.Prefix + Convert.ToBase64String([7, 9, 0, 0, 0, 1]).TrimEnd('='), 1, out _));
        Assert.True(McpVersion.TryDecode(good, 2, out var values));
        Assert.Equal([1, 2], values.Cast<int>());
    }

    [Fact]
    public void Every_query_that_the_tool_accepts_passes_the_service_check()
    {
        var orders = Orders;
        var view = World.Value.Exposure.View(orders);
        var filters = McpFilterArgument.Read(Json("""
            {"total":{"min":1,"max":20},"status":{"value":"New"},"placed_at":{"min":"2026-12-01"},"paid":{"value":true},"code":{"value":"00000000-0000-0000-0000-000000000001"}}
            """));

        var query = EntityReadTools.Query(orders, view, " A ", filters, "total", descending: true, page: AdminEntityService.MaxPageIndex, pageSize: AdminMcpRows.MaxPageSize, deleted: false);
        AdminEntityService.Check(orders, query);
        var plain = EntityReadTools.Query(orders, view, null, [], null, false, 0, 1, false);
        AdminEntityService.Check(orders, plain);

        Assert.Equal("A", query.Search);
        Assert.Equal(5, query.Filters.Count);
    }

    [Fact]
    public void The_service_refuses_key_order_with_a_sort_column()
    {
        var query = new AdminEntityQuery { SortBy = "total", KeyOrder = true };

        Assert.Throws<ArgumentException>(() => AdminEntityService.Check(Orders, query));
        AdminEntityService.Check(Orders, new AdminEntityQuery { KeyOrder = true });
    }

    [Fact]
    public void The_names_of_kinds_and_filters()
    {
        Assert.Equal("latlng", McpValues.KindName(AdminEntityKind.LatLng));
        Assert.Equal("json", McpValues.KindName(AdminEntityKind.Json));
        Assert.Equal("unsupported", McpValues.KindName(AdminEntityKind.Unsupported));
        Assert.Equal("contains", McpValues.FilterName(AdminFilterKind.Contains));
        Assert.Null(McpValues.FilterName(null));
    }

    [Fact]
    public void A_refusal_has_the_argument_only_for_invalid_argument()
    {
        var invalid = AdminMcpResult.Error(AdminMcpRefusal.InvalidArgument("filters.total.min"));
        var other = AdminMcpResult.Error(new AdminMcpRefusal(AdminMcpErrorCodes.RowNotFound));

        Assert.Equal("filters.total.min", invalid.StructuredContent!.Value.GetProperty("error").GetProperty("argument").GetString());
        Assert.False(other.StructuredContent!.Value.GetProperty("error").TryGetProperty("argument", out _));
        Assert.NotNull(AdminMcpErrorCodes.MessageOf(AdminMcpErrorCodes.EntityNotFound));
        Assert.NotNull(AdminMcpErrorCodes.MessageOf(AdminMcpErrorCodes.RevealNotAllowed));
    }
}
