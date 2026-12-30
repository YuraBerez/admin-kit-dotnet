using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tests.Pipeline;
using AdminKit.Mcp.Tools;
using Microsoft.EntityFrameworkCore;
using static AdminKit.Mcp.Tests.Tools.StoreHost;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>The entity read tools over the SDK client on an in-process host (ADR-0024, amendment "entity read tools").</summary>
public sealed class EntityReadToolTests
{
    private static readonly string[] ReadTools = ["whoami", "list_entities", "describe_entity", "search_rows", "get_row"];

    private static List<string> Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    [Fact]
    public async Task A_read_only_token_lists_the_five_read_tools_with_their_pinned_schemas_and_the_notice()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);

        var tools = (await client.ListToolsAsync()).Where(t => ReadTools.Contains(t.Name)).ToList();

        Assert.Equal(ReadTools, tools.Select(t => t.Name));
        Assert.All(tools, t =>
        {
            Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.EndsWith(AdminMcpToolRegistration.Notice, t.Description, StringComparison.Ordinal);
            Assert.False(t.ProtocolTool.InputSchema.GetProperty("additionalProperties").GetBoolean());
        });
        var search = tools.Single(t => t.Name == "search_rows").ProtocolTool.InputSchema;
        Assert.Equal(EntityReadTools.SearchKeys.Order(StringComparer.Ordinal), search.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Whoami_shows_the_admin_the_limits_and_the_entities_and_no_write_flag_for_a_read_only_token()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);

        var data = await DataAsync(client, "whoami");

        Assert.Equal(host.Probe.AdminId.ToString(), data.GetProperty("admin").GetProperty("id").GetString());
        Assert.Equal("Token admin", data.GetProperty("admin").GetProperty("name").GetString());
        var token = data.GetProperty("token");
        Assert.True(token.GetProperty("read_only").GetBoolean());
        Assert.False(token.GetProperty("mfa_grade").GetBoolean());
        Assert.Equal(1000, data.GetProperty("limits").GetProperty("row_budget_per_hour").GetInt32());
        Assert.Equal(120, data.GetProperty("limits").GetProperty("calls_per_minute").GetInt32());
        var entities = data.GetProperty("entities").EnumerateArray().ToList();
        Assert.DoesNotContain(entities, e => e.GetProperty("key").GetString() == "tags");
        var orders = entities.Single(e => e.GetProperty("key").GetString() == "orders").GetProperty("access");
        Assert.False(orders.GetProperty("update").GetBoolean());
        Assert.False(orders.GetProperty("reveal").GetBoolean());
        Assert.Empty(orders.GetProperty("actions").EnumerateArray());
    }

    [Fact]
    public async Task Whoami_with_a_real_token_has_its_name_prefix_and_expiry_and_the_MFA_grade_inside_the_window()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await StartAsync(time: time, realTokens: true);
        var admin = await TokenWorld.SuperAdminAsync(host.Services);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, mfa: true, name: "Agent one");
        await using var client = await host.McpClientAsync(McpHost.Endpoint, issued.Token);

        var token = (await DataAsync(client, "whoami")).GetProperty("token");

        Assert.Equal(issued.Id.ToString(), token.GetProperty("id").GetString());
        Assert.Equal("Agent one", token.GetProperty("name").GetString());
        Assert.Equal(issued.Prefix, token.GetProperty("prefix").GetString());
        Assert.Equal(McpValues.Iso(issued.ExpiresAt.UtcDateTime), token.GetProperty("expires_at").GetString());
        Assert.True(token.GetProperty("mfa_grade").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, token.GetProperty("mfa_until").ValueKind);
        Assert.DoesNotContain(issued.Token, token.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_entities_shows_only_readable_entities_that_are_not_excluded_with_the_access_flags()
    {
        await using var host = await StartAsync();
        await AsAdminAsync(host, "adminkit_mcp.use", "entities.orders.read", "entities.orders.update", "entities.archived.read", "entities.archived.delete");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var items = (await DataAsync(client, "list_entities")).GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(["orders", "archived"], items.Select(i => i.GetProperty("key").GetString()).Order(StringComparer.Ordinal).Reverse());
        var orders = items.Single(i => i.GetProperty("key").GetString() == "orders");
        Assert.Equal("Orders", orders.GetProperty("display_name").GetString());
        var access = orders.GetProperty("access");
        Assert.True(access.GetProperty("update").GetBoolean());
        Assert.True(access.GetProperty("reveal").GetBoolean());
        Assert.False(access.GetProperty("create").GetBoolean());
        Assert.False(access.GetProperty("deleted_rows").GetBoolean());
        Assert.False(access.GetProperty("unlimited_rows").GetBoolean());
        Assert.True(items.Single(i => i.GetProperty("key").GetString() == "archived").GetProperty("access").GetProperty("deleted_rows").GetBoolean());
    }

    [Fact]
    public async Task Unlimited_rows_is_true_only_for_an_export_admin_inside_the_MFA_window()
    {
        await using var host = await StartAsync();
        await using var plain = await host.McpClientAsync(McpHost.Endpoint);
        await using var mfa = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);

        static bool Unlimited(JsonElement data) => data.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("key").GetString() == "orders").GetProperty("access").GetProperty("unlimited_rows").GetBoolean();

        Assert.False(Unlimited(await DataAsync(plain, "list_entities")));
        Assert.True(Unlimited(await DataAsync(mfa, "list_entities")));
    }

    [Fact]
    public async Task An_excluded_and_an_unknown_entity_give_the_same_error_and_the_same_audit_reason()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (_, excluded) = await CallAsync(client, "describe_entity", new() { ["entity"] = "tags" });
        var (_, unknown) = await CallAsync(client, "describe_entity", new() { ["entity"] = "nothing" });
        var (_, search) = await CallAsync(client, "search_rows", new() { ["entity"] = "tags" });
        var (_, get) = await CallAsync(client, "get_row", new() { ["entity"] = "tags", ["id"] = "1" });

        Assert.Equal(unknown.GetRawText(), excluded.GetRawText());
        Assert.Equal(unknown.GetRawText(), search.GetRawText());
        Assert.Equal(unknown.GetRawText(), get.GetRawText());
        Assert.Equal(AdminMcpErrorCodes.EntityNotFound, TestTools_Code(unknown));
        var failed = await TestToolsAudit(host);
        Assert.All(failed, e => Assert.Equal(AdminMcpErrorCodes.EntityNotFound, e.Reason));
        Assert.Equal(4, failed.Count);
    }

    [Fact]
    public async Task Describe_without_read_gives_missing_permission_and_no_column_keys()
    {
        await using var host = await StartAsync();
        await AsAdminAsync(host, "adminkit_mcp.use");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var describe = await ErrorAsync(client, "describe_entity", new() { ["entity"] = "orders" });
        var search = await ErrorAsync(client, "search_rows", new() { ["entity"] = "orders", ["sort_by"] = "no_such_column" });

        Assert.Equal(AdminMcpErrorCodes.MissingPermission, describe.GetProperty("code").GetString());
        Assert.Equal(AdminMcpErrorCodes.MissingPermission, search.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Describe_shows_columns_fields_children_and_masks_crossing_members_without_CLR_names()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "describe_entity", new() { ["entity"] = "orders" });
        var raw = data.GetRawText();

        Assert.Equal("exact", data.GetProperty("count").GetString());
        Assert.True(data.GetProperty("search").GetBoolean());
        var columns = data.GetProperty("columns").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!);
        Assert.Equal("range", columns["total"].GetProperty("filter").GetString());
        Assert.Equal("desc", columns["placed_at"].GetProperty("default_sort").GetString());
        Assert.Equal(["New", "Paid", "Shipped"], Strings(columns["status"].GetProperty("choices")));
        foreach (var key in new[] { "customer_card", "tag_label", "summary" })
        {
            Assert.True(columns[key].GetProperty("sensitive").GetBoolean(), key);
            Assert.False(columns[key].GetProperty("revealable").GetBoolean(), key);
            Assert.False(columns[key].GetProperty("sortable").GetBoolean(), key);
            Assert.Equal(JsonValueKind.Null, columns[key].GetProperty("filter").ValueKind);
        }

        Assert.True(columns["secret"].GetProperty("sensitive").GetBoolean());
        Assert.True(columns["secret"].GetProperty("revealable").GetBoolean());
        Assert.Equal("customers", columns["customer_id"].GetProperty("reference").GetProperty("entity").GetString());
        var fields = data.GetProperty("fields").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!);
        Assert.True(fields["number"].GetProperty("writable_on_update").GetBoolean());
        Assert.Equal(40, fields["number"].GetProperty("max_length").GetInt32());
        Assert.True(fields["number"].GetProperty("required").GetBoolean());
        Assert.False(fields["customer_card"].GetProperty("writable_on_update").GetBoolean());
        Assert.Equal(JsonValueKind.Null, fields["tag_id"].GetProperty("reference").GetProperty("entity").ValueKind);
        var children = data.GetProperty("children").EnumerateArray().ToList();
        var lines = Assert.Single(children);
        Assert.Equal("lines", lines.GetProperty("key").GetString());
        Assert.Equal(20, lines.GetProperty("max_rows").GetInt32());
        Assert.True(lines.GetProperty("columns").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "cost_price").GetProperty("sensitive").GetBoolean());
        Assert.DoesNotContain("System.", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("AdminKit.Mcp.Tests", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Describe_with_a_read_only_token_has_no_writable_field_and_no_rules()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);

        var fields = (await DataAsync(client, "describe_entity", new() { ["entity"] = "orders" })).GetProperty("fields").EnumerateArray().ToList();

        Assert.All(fields, f =>
        {
            Assert.False(f.GetProperty("writable_on_update").GetBoolean());
            Assert.False(f.TryGetProperty("max_length", out _));
            Assert.False(f.GetProperty("revealable").GetBoolean());
        });
    }

    [Fact]
    public async Task A_reference_target_that_the_admin_cannot_read_is_null_and_its_text_hidden()
    {
        await using var host = await StartAsync();
        await AsAdminAsync(host, "adminkit_mcp.use", "entities.orders.read");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var columns = (await DataAsync(client, "describe_entity", new() { ["entity"] = "orders" })).GetProperty("columns");
        var rows = await DataAsync(client, "search_rows", new() { ["entity"] = "orders" });

        Assert.Equal(JsonValueKind.Null, columns.EnumerateArray().Single(c => c.GetProperty("key").GetString() == "customer_id").GetProperty("reference").GetProperty("entity").ValueKind);
        var reference = rows.GetProperty("items")[0].GetProperty("values").GetProperty("customer_id");
        Assert.Equal(1, reference.GetProperty("key").GetInt32());
        Assert.True(reference.GetProperty("hidden").GetBoolean());
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("text").ValueKind);
    }

    [Fact]
    public async Task Search_returns_a_page_with_the_values_masks_and_the_paging()
    {
        await using var host = await StartAsync(orders: 5);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "search_rows", new() { ["entity"] = "orders", ["page_size"] = 2 });
        var last = await DataAsync(client, "search_rows", new() { ["entity"] = "orders", ["page_size"] = 2, ["page"] = 2 });

        var items = data.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["5", "4"], items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal(1, data.GetProperty("next_page").GetInt32());
        Assert.Equal(5, data.GetProperty("total_count").GetInt64());
        Assert.Equal(JsonValueKind.Null, last.GetProperty("next_page").ValueKind);
        var values = items[0].GetProperty("values");
        Assert.Equal("A-5", values.GetProperty("number").GetString());
        Assert.Equal(52.5, values.GetProperty("total").GetDouble());
        Assert.Equal("Shipped", values.GetProperty("status").GetString());
        Assert.Equal("2026-12-05T08:30:00Z", values.GetProperty("placed_at").GetString());
        Assert.Equal("00000000-0000-0000-0000-000000000005", values.GetProperty("code").GetString());
        Assert.False(values.GetProperty("paid").GetBoolean());
        Assert.Equal("Ada", values.GetProperty("customer_id").GetProperty("text").GetString());
        Assert.Equal(McpValues.MaskedText, values.GetProperty("secret").GetString());
        Assert.Equal(["customer_card", "tag_label", "summary", "secret"], Strings(items[0].GetProperty("masked")));
        Assert.DoesNotContain(CardMarker, data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(SecretMarker, data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("tag-label-marker", data.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(3, Used(host, "orders"));
    }

    [Fact]
    public async Task Search_filters_and_sorts_by_each_filter_kind()
    {
        await using var host = await StartAsync(orders: 6);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        async Task<List<string>> Ids(Dictionary<string, object?> args)
        {
            args["entity"] = "orders";
            return [.. (await DataAsync(client, "search_rows", args)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!)];
        }

        Assert.Equal(["2", "3"], await Ids(new() { ["filters"] = new Dictionary<string, object> { ["total"] = new Dictionary<string, object> { ["min"] = 20, ["max"] = 35 } }, ["sort_by"] = "total" }));
        Assert.Equal(["3", "6"], await Ids(new() { ["filters"] = new Dictionary<string, object> { ["status"] = new Dictionary<string, object> { ["value"] = "New" } }, ["sort_by"] = "number" }));
        Assert.Equal(["6", "4", "2"], await Ids(new() { ["filters"] = new Dictionary<string, object> { ["paid"] = new Dictionary<string, object> { ["value"] = true } } }));
        Assert.Equal(["2", "3"], await Ids(new() { ["filters"] = new Dictionary<string, object> { ["placed_at"] = new Dictionary<string, object> { ["min"] = "2026-12-02", ["max"] = "2026-12-03" } }, ["sort_by"] = "placed_at" }));
        Assert.Equal(["4"], await Ids(new() { ["filters"] = new Dictionary<string, object> { ["code"] = new Dictionary<string, object> { ["value"] = "00000000-0000-0000-0000-000000000004" } } }));
        Assert.Equal(["5"], await Ids(new() { ["search"] = " A-5 " }));
        Assert.Equal(["1", "2", "3", "4", "5", "6"], await Ids(new() { ["sort_by"] = "total" }));
        Assert.Equal(["6", "5", "4", "3", "2", "1"], await Ids(new() { ["sort_by"] = "total", ["sort_descending"] = true }));
    }

    [Theory]
    [InlineData("""{"entity":"orders","filters":{"customer_card":{"value":"x"}}}""", "filters.customer_card")]
    [InlineData("""{"entity":"orders","filters":{"secret":{"value":"x"}}}""", "filters.secret")]
    [InlineData("""{"entity":"orders","sort_by":"summary"}""", "sort_by")]
    [InlineData("""{"entity":"orders","sort_by":"status"}""", "sort_by")]
    [InlineData("""{"entity":"orders","filters":{"total":{"value":1}}}""", "filters.total")]
    [InlineData("""{"entity":"orders","filters":{"status":{"value":"paid"}}}""", "filters.status.value")]
    [InlineData("""{"entity":"orders","filters":{"status":{"value":"1"}}}""", "filters.status.value")]
    [InlineData("""{"entity":"orders","filters":{"total":{"min":"ten"}}}""", "filters.total.min")]
    [InlineData("""{"entity":"orders","filters":{"placed_at":{"min":"2026-12-02T10:00:00"}}}""", "filters.placed_at.min")]
    [InlineData("""{"entity":"orders","filters":{"number":{"value":"x"}}}""", "filters.number")]
    [InlineData("""{"entity":"orders","filters":{"no_such_column":{"value":"x"}}}""", "filters")]
    [InlineData("""{"entity":"orders","deleted":true}""", "deleted")]
    [InlineData("""{"entity":"shipments","search":"x"}""", "search")]
    [InlineData("""{"entity":"customers","sort_by":"name"}""", "sort_by")]
    [InlineData("""{"entity":"orders","page_size":51}""", "page_size")]
    [InlineData("""{"entity":"orders","page_size":0}""", "page_size")]
    [InlineData("""{"entity":"orders","page":100001}""", "page")]
    [InlineData("""{"entity":"orders","search":"   "}""", "search")]
    [InlineData("""{"entity":"orders","unknown_key":1}""", null)]
    [InlineData("""{"entity":"orders","Bad Key!":1}""", null)]
    [InlineData("""{"entity":"Orders"}""", "entity")]
    [InlineData("""{"entity":"orders","filters":{"status":{"value":"New","min":1}}}""", "filters")]
    [InlineData("""{"entity":"orders","filters":{"total":{}}}""", "filters")]
    [InlineData("""{"entity":"orders","sort_descending":"yes"}""", "sort_descending")]
    public async Task Search_refuses_each_bad_argument_with_its_path_and_never_the_value(string args, string? argument)
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var parsed = JsonSerializer.Deserialize<Dictionary<string, object?>>(args)!;

        var error = await ErrorAsync(client, "search_rows", parsed);

        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, error.GetProperty("code").GetString());
        Assert.Equal(argument, error.TryGetProperty("argument", out var named) ? named.GetString() : null);
        Assert.DoesNotContain("unknown_key", error.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("no_such_column", error.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Bad Key", error.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("ten", error.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0, Used(host, "orders"));
    }

    [Fact]
    public async Task Twenty_one_filters_are_refused()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var filters = Enumerable.Range(0, 21).ToDictionary(i => $"f{i}", _ => (object)new Dictionary<string, object> { ["value"] = 1 });

        var error = await ErrorAsync(client, "search_rows", new() { ["entity"] = "orders", ["filters"] = filters });

        Assert.Equal("filters", error.GetProperty("argument").GetString());
    }

    [Fact]
    public async Task A_crossing_default_sort_gives_key_order_and_the_entity_with_no_count_has_no_total()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "search_rows", new() { ["entity"] = "shipments" });
        var describe = await DataAsync(client, "describe_entity", new() { ["entity"] = "shipments" });

        Assert.Equal(["1", "2", "3"], data.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, data.GetProperty("total_count").ValueKind);
        Assert.Equal("none", describe.GetProperty("count").GetString());
        Assert.False(describe.GetProperty("search").GetBoolean());
        Assert.DoesNotContain(CardMarker, data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleted_rows_need_the_delete_permission()
    {
        await using var host = await StartAsync();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            db.Archived.AddRange(new Archived { Name = "gone", DeletedAt = Start }, new Archived { Name = "here" });
            await db.SaveChangesAsync();
        }

        await using var super = await host.McpClientAsync(McpHost.Endpoint);
        var deleted = await DataAsync(super, "search_rows", new() { ["entity"] = "archived", ["deleted"] = true });
        await AsAdminAsync(host, "adminkit_mcp.use", "entities.archived.read");
        await using var reader = await host.McpClientAsync(McpHost.Endpoint);
        var refused = await ErrorAsync(reader, "search_rows", new() { ["entity"] = "archived", ["deleted"] = true });

        Assert.Equal("gone", deleted.GetProperty("items")[0].GetProperty("values").GetProperty("name").GetString());
        Assert.Equal(AdminMcpErrorCodes.MissingPermission, refused.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_budget_reserves_the_page_size_and_export_in_the_MFA_window_has_no_budget()
    {
        await using var host = await StartAsync(orders: 3, mcp: m => m.RowBudgetPerHour = 50);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await using var mfa = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);

        await DataAsync(client, "search_rows", new() { ["entity"] = "orders" });
        var error = await ErrorAsync(client, "search_rows", new() { ["entity"] = "orders", ["page_size"] = 48 });
        for (var i = 0; i < 20; i++)
        {
            await DataAsync(mfa, "search_rows", new() { ["entity"] = "orders", ["page_size"] = 50 });
        }

        Assert.Equal(AdminMcpErrorCodes.RowBudgetExceeded, error.GetProperty("code").GetString());
        Assert.Equal(47, error.GetProperty("rows_left").GetInt32());
        Assert.Equal(3, Used(host, "orders"));
    }

    [Fact]
    public async Task The_aggregate_has_the_row_ids_and_no_search_text_or_filter_value()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(orders: 3, time: time);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        await DataAsync(client, "search_rows", new() { ["entity"] = "orders", ["search"] = "search-marker-text" });
        await DataAsync(client, "search_rows", new() { ["entity"] = "orders", ["filters"] = new Dictionary<string, object> { ["status"] = new Dictionary<string, object> { ["value"] = "Paid" } } });
        await DataAsync(client, "describe_entity", new() { ["entity"] = "customers" });
        await FlushAsync(host, time);

        var reads = await TestTools.AuditAsync(host, McpAuditActions.ToolRead);
        var search = reads.Single(e => e.TargetId == "search_rows");
        using var after = JsonDocument.Parse(search.After!);
        Assert.Equal("orders", after.RootElement.GetProperty("entity").GetString());
        Assert.Equal(["1"], Strings(after.RootElement.GetProperty("row_ids")));
        Assert.Equal(2, after.RootElement.GetProperty("calls").GetInt32());
        var describe = reads.Single(e => e.TargetId == "describe_entity");
        Assert.Contains("customers", describe.After!, StringComparison.Ordinal);
        var all = await AllAuditAsync(host);
        Assert.DoesNotContain("search-marker-text", all, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Paid\"", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_row_masks_sensitive_and_crossing_values_and_cuts_long_text_and_has_the_version()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });

        Assert.Equal("1", data.GetProperty("id").GetString());
        Assert.Equal("A-1", data.GetProperty("title").GetString());
        var values = data.GetProperty("values");
        Assert.Equal("2026-12-01", values.GetProperty("day").GetString());
        Assert.Equal("09:15:30", values.GetProperty("at").GetString());
        Assert.Equal(McpValues.RowLength, values.GetProperty("note").GetString()!.Length);
        Assert.Equal(["note"], Strings(data.GetProperty("truncated")));
        Assert.Equal(["secret", "customer_card"], Strings(data.GetProperty("masked")));
        var tag = values.GetProperty("tag_id");
        Assert.True(tag.GetProperty("hidden").GetBoolean());
        Assert.Equal(JsonValueKind.Null, tag.GetProperty("text").ValueKind);
        Assert.DoesNotContain("tag-label-marker", data.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("Ada", values.GetProperty("customer_id").GetProperty("text").GetString());
        Assert.False(data.GetProperty("revealed").GetBoolean());
        Assert.StartsWith(McpVersion.Prefix, data.GetProperty("version").GetString(), StringComparison.Ordinal);
        Assert.True(McpVersion.TryDecode(data.GetProperty("version").GetString(), 1, out var version));
        Assert.Equal(7L, version[0]);
        Assert.DoesNotContain(SecretMarker, data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(CardMarker, data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_row_has_only_the_readable_registered_child_tables_cut_to_20_and_masked_and_charges_them()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time: time);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });
        await FlushAsync(host, time);

        var table = Assert.Single(data.GetProperty("children").EnumerateArray());
        Assert.Equal("lines", table.GetProperty("key").GetString());
        Assert.Equal(20, table.GetProperty("rows").GetArrayLength());
        Assert.True(table.GetProperty("truncated").GetBoolean());
        Assert.Equal(10, table.GetProperty("rows_omitted").GetInt32());
        Assert.False(table.GetProperty("more").GetBoolean());
        Assert.Equal("table_limit", table.GetProperty("reason").GetString());
        var row = table.GetProperty("rows")[0];
        Assert.Equal("SKU-1", row.GetProperty("sku").GetString());
        Assert.Equal(McpValues.MaskedText, row.GetProperty("cost_price").GetString());
        Assert.DoesNotContain(CostMarker, data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("note one", data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("child-tag", data.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(21, Used(host, "orders"));
        var read = (await TestTools.AuditAsync(host, McpAuditActions.ToolRead)).Single(e => e.TargetId == "get_row");
        using var after = JsonDocument.Parse(read.After!);
        Assert.Equal(21, after.RootElement.GetProperty("rows").GetInt32());
        Assert.Equal(["1"], Strings(after.RootElement.GetProperty("row_ids")));
    }

    [Fact]
    public async Task A_child_table_of_a_type_that_the_admin_cannot_read_is_left_out_and_not_charged()
    {
        await using var host = await StartAsync();
        await AsAdminAsync(host, "adminkit_mcp.use", "entities.orders.read");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });
        var describe = await DataAsync(client, "describe_entity", new() { ["entity"] = "orders" });

        Assert.Empty(data.GetProperty("children").EnumerateArray());
        Assert.Empty(describe.GetProperty("children").EnumerateArray());
        Assert.Equal(1, Used(host, "orders"));
    }

    [Fact]
    public async Task A_low_budget_returns_the_row_and_the_child_rows_that_fit()
    {
        await using var host = await StartAsync(mcp: m => m.RowBudgetPerHour = 50);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });
        await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });

        var data = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });
        var refused = await ErrorAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });

        var table = data.GetProperty("children")[0];
        Assert.Equal(7, table.GetProperty("rows").GetArrayLength());
        Assert.Equal("row_budget", table.GetProperty("reason").GetString());
        Assert.Equal(23, table.GetProperty("rows_omitted").GetInt32());
        Assert.Equal(50, Used(host, "orders"));
        Assert.Equal(AdminMcpErrorCodes.RowBudgetExceeded, refused.GetProperty("code").GetString());
        Assert.Equal(0, refused.GetProperty("rows_left").GetInt32());
    }

    [Fact]
    public async Task A_missing_row_is_row_not_found_and_charges_nothing()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var error = await ErrorAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "999" });

        Assert.Equal(AdminMcpErrorCodes.RowNotFound, error.GetProperty("code").GetString());
        Assert.Equal(0, Used(host, "orders"));
        Assert.Contains(await TestToolsAudit(host), e => e.Reason == AdminMcpErrorCodes.RowNotFound);
    }

    [Fact]
    public async Task A_reveal_shows_the_own_sensitive_value_writes_one_entry_and_keeps_crossing_and_child_values_masked()
    {
        await using var host = await StartAsync(services: s => s.AddScoped<Tokens.IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1", ["reveal_sensitive"] = true });

        Assert.True(data.GetProperty("revealed").GetBoolean());
        Assert.Equal(SecretMarker + "1", data.GetProperty("values").GetProperty("secret").GetString());
        Assert.Equal(McpValues.MaskedText, data.GetProperty("values").GetProperty("customer_card").GetString());
        Assert.Equal(["customer_card"], Strings(data.GetProperty("masked")));
        Assert.DoesNotContain(CostMarker, data.GetRawText(), StringComparison.Ordinal);
        var reveal = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.RowReveal));
        Assert.Equal("1", reveal.TargetId);
        Assert.DoesNotContain(SecretMarker, reveal.After!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reveal_on_an_entity_without_the_opt_in_is_refused_and_reads_nothing()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var error = await ErrorAsync(client, "get_row", new() { ["entity"] = "customers", ["id"] = "1", ["reveal_sensitive"] = true });

        Assert.Equal(AdminMcpErrorCodes.RevealNotAllowed, error.GetProperty("code").GetString());
        Assert.Equal(0, Used(host, "customers"));
    }

    [Fact]
    public async Task A_reveal_with_a_read_only_token_is_refused()
    {
        await using var host = await StartAsync();
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);

        var error = await ErrorAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1", ["reveal_sensitive"] = true });

        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, error.GetProperty("code").GetString());
        Assert.Empty(await TestTools.AuditAsync(host, McpAuditActions.RowReveal));
    }

    [Fact]
    public async Task A_reveal_without_update_is_missing_permission_and_writes_no_reveal_entry()
    {
        await using var host = await StartAsync(services: s => s.AddScoped<Tokens.IMcpTokenCheck, PassingCheck>());
        await AsAdminAsync(host, "adminkit_mcp.use", "entities.orders.read");
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var error = await ErrorAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1", ["reveal_sensitive"] = true });

        Assert.Equal(AdminMcpErrorCodes.MissingPermission, error.GetProperty("code").GetString());
        Assert.Empty(await TestTools.AuditAsync(host, McpAuditActions.RowReveal));
    }

    [Fact]
    public async Task A_revoked_token_in_the_cache_cannot_reveal_and_the_rejection_is_audited()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await StartAsync(time: time, realTokens: true);
        var admin = await TokenWorld.SuperAdminAsync(host.Services);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, readOnly: false);
        await using var client = await host.McpClientAsync(McpHost.Endpoint, issued.Token);
        await DataAsync(client, "whoami");
        await TokenWorld.InUnitAsync(host.Services, async (db, ct) =>
        {
            var row = await db.McpTokens.SingleAsync(t => t.Id == issued.Id, ct);
            row.RevokedAt = time.Now;
            await db.SaveChangesAsync(ct);
            return true;
        });

        var error = await ErrorAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1", ["reveal_sensitive"] = true });

        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, error.GetProperty("code").GetString());
        Assert.Single(await TestTools.AuditAsync(host, Tokens.McpRejectedAudit.Action));
        Assert.Empty(await TestTools.AuditAsync(host, McpAuditActions.RowReveal));
    }

    [Fact]
    public async Task A_failed_reveal_entry_gives_service_error_and_no_data()
    {
        await using var host = await StartAsync(services: s => s.AddScoped<Tokens.IMcpTokenCheck, PassingCheck>());
        await TestTools.FailAuditAsync(host, McpAuditActions.RowReveal);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await CallAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1", ["reveal_sensitive"] = true });

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, TestTools.Code(json));
        Assert.DoesNotContain(SecretMarker, json.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reveal_of_a_row_with_no_own_sensitive_member_on_the_detail_page_is_not_a_reveal()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time: time, mcp: m => m.Entity("ledgers", e => e.AllowUpdate().RevealSensitive()), services: s => s.AddScoped<Tokens.IMcpTokenCheck, PassingCheck>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            db.Ledgers.Add(new Ledger { Id = 1, Memo = "memo" });
            await db.SaveChangesAsync();
        }

        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var data = await DataAsync(client, "get_row", new() { ["entity"] = "ledgers", ["id"] = "1", ["reveal_sensitive"] = true });
        await FlushAsync(host, time);

        Assert.False(data.GetProperty("revealed").GetBoolean());
        Assert.Empty(await TestTools.AuditAsync(host, McpAuditActions.RowReveal));
        var read = (await TestTools.AuditAsync(host, McpAuditActions.ToolRead)).Single(e => e.TargetId == "get_row");
        Assert.Contains("\"1\"", read.After!, StringComparison.Ordinal);
    }

    private static string? TestTools_Code(JsonElement json) => TestTools.Code(json);

    private static async Task<List<Audit.AdminAuditEntryRow>> TestToolsAudit(McpHost host) =>
        [.. (await TestTools.AuditAsync(host, McpAuditActions.ToolCall)).Where(e => e.Outcome == "failed")];
}
