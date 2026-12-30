using System.Text.Json;
using AdminKit.Audit;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tests.Pipeline;
using AdminKit.Mcp.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>Permission, MFA window, fail closed, kinds and the call entry of the audit tools.</summary>
public sealed class AuditAccessTests
{
    private static string Err(JsonElement json) => TestTools.Code(json) ?? "none";

    [Theory]
    [InlineData("search_audit")]
    [InlineData("get_audit_entry")]
    public async Task An_admin_without_audit_read_gets_missing_permission_no_data_and_a_failed_entry(string tool)
    {
        await using var world = await AuditWorld.StartAsync();
        world.Auth.AdminId = await world.AdminAsync("adminkit_mcp.use");
        await world.SeedAsync(AuditWorld.Start.AddHours(-1), r => r.ActorName = "Marker Person");

        var (result, json) = await TestTools.CallAsync(world.Client, tool, tool == "search_audit" ? new() : new() { ["id"] = 1 });

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.MissingPermission, Err(json));
        Assert.DoesNotContain("Marker Person", json.GetRawText(), StringComparison.Ordinal);
        var failed = Assert.Single(await world.CallEntriesAsync(), e => e.TargetId == tool);
        Assert.Equal("failed", failed.Outcome.ToString());
        Assert.Equal(AdminMcpErrorCodes.MissingPermission, failed.Reason);
    }

    [Theory]
    [InlineData("search_audit")]
    [InlineData("get_audit_entry")]
    public async Task An_admin_with_audit_read_and_a_token_outside_the_window_gets_mfa_required_not_missing_permission(string tool)
    {
        await using var world = await AuditWorld.StartAsync();
        world.Auth.AdminId = await world.AdminAsync("adminkit_mcp.use", "audit.read");
        world.Auth.MfaUntil = DateTimeOffset.MinValue;

        var (_, json) = await TestTools.CallAsync(world.Client, tool, tool == "search_audit" ? new() : new() { ["id"] = 1 });

        Assert.Equal(AdminMcpErrorCodes.MfaRequired, Err(json));
    }

    [Fact]
    public async Task The_same_token_works_before_the_window_ends_and_gets_mfa_required_after_it()
    {
        await using var world = await AuditWorld.StartAsync();
        await world.SeedAsync(AuditWorld.Start.AddHours(-1));
        world.Auth.MfaUntil = AuditWorld.Start.AddMinutes(10);

        var (before, _) = await world.SearchAsync();
        world.Time.Advance(TimeSpan.FromMinutes(11));
        var (after, json) = await world.SearchAsync();

        Assert.False(before.IsError ?? false);
        Assert.True(after.IsError);
        Assert.Equal(AdminMcpErrorCodes.MfaRequired, Err(json));
    }

    [Fact]
    public async Task The_tools_are_listed_for_a_token_outside_the_window_and_are_registered_as_read_only_audit_reads()
    {
        await using var world = await AuditWorld.StartAsync();
        world.Auth.MfaUntil = DateTimeOffset.MinValue;

        var names = (await world.Client.ListToolsAsync()).Select(t => t.Name).ToList();
        var registrations = world.Host.Services.GetRequiredService<AdminMcpTools>().Registrations;

        Assert.Contains("search_audit", names);
        Assert.Contains("get_audit_entry", names);
        foreach (var name in new[] { "search_audit", "get_audit_entry" })
        {
            var registration = registrations.Single(r => r.Tool.ProtocolTool.Name == name);
            Assert.Equal(AdminMcpToolKind.AuditRead, registration.Kind);
            Assert.True(registration.Tool.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.EndsWith(AdminMcpToolRegistration.Notice, registration.Tool.ProtocolTool.Description, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_Read_tool_that_uses_the_audit_helper_fails_closed_with_no_data_and_a_failed_entry()
    {
        await using var world = await AuditWorld.StartAsync(services: s => s.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
            {
                var page = await TestTools.Call(r).AuditLog.ListAsync(new AdminAuditPageRequest(new AdminAuditFilter(), 5), ct);
                return AdminMcpResult.Ok(page.Items.Select(i => i.ActorName).ToList());
            },
            "t_wrong_kind",
            "Reads the audit log as a Read tool.",
            AdminMcpToolKind.Read)));
        await world.SeedAsync(AuditWorld.Start.AddHours(-1), r => r.ActorName = "Marker Person");

        var (result, json) = await TestTools.CallAsync(world.Client, "t_wrong_kind");

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, Err(json));
        Assert.DoesNotContain("Marker Person", json.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, Assert.Single(await world.CallEntriesAsync(), e => e.TargetId == "t_wrong_kind").Reason);
    }

    [Theory]
    [InlineData("search_audit")]
    [InlineData("get_audit_entry")]
    public async Task A_failing_call_entry_gives_service_error_and_no_item_in_content_or_structured_content(string tool)
    {
        await using var world = await AuditWorld.StartAsync();
        var id = await world.SeedAsync(AuditWorld.Start.AddHours(-1), r => r.ActorName = "Marker Person");
        await TestTools.FailAuditAsync(world.Host, McpAuditActions.ToolCall);

        var (result, json) = await TestTools.CallAsync(world.Client, tool, tool == "search_audit" ? new() { ["module"] = "seed" } : new() { ["id"] = id });

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, Err(json));
        Assert.False(json.TryGetProperty("data", out _));
        var all = json.GetRawText() + string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.DoesNotContain("Marker Person", all, StringComparison.Ordinal);
        Assert.DoesNotContain("items", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tool_that_throws_after_the_reader_returned_gives_no_data_and_a_failed_entry()
    {
        await using var world = await AuditWorld.StartAsync(services: s => s.AddSingleton(AdminMcpToolRegistration.Create(
            new Func<RequestContext<CallToolRequestParams>, CancellationToken, Task<AdminMcpResult<int>>>(async (r, ct) =>
            {
                await TestTools.Call(r).AuditLog.ListAsync(new AdminAuditPageRequest(new AdminAuditFilter(), 5), ct);
                throw new InvalidOperationException("after the reader");
            }),
            "t_audit_throw",
            "Reads, then fails.",
            AdminMcpToolKind.AuditRead)));
        await world.SeedAsync(AuditWorld.Start.AddHours(-1), r => r.ActorName = "Marker Person");

        var (result, json) = await TestTools.CallAsync(world.Client, "t_audit_throw");

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, Err(json));
        Assert.DoesNotContain("Marker Person", json.GetRawText(), StringComparison.Ordinal);
        var failed = Assert.Single(await world.CallEntriesAsync(), e => e.TargetId == "t_audit_throw");
        Assert.Equal("failed", failed.Outcome.ToString());
        Assert.DoesNotContain("entry_ids", failed.After ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_call_entry_lists_the_page_IDs_in_order_one_ID_for_get_and_none_for_an_unknown_ID_or_ID_0()
    {
        await using var world = await AuditWorld.StartAsync();
        var ids = new List<long>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await world.SeedAsync(AuditWorld.Start.AddMinutes(-i - 1)));
        }

        var (_, page) = await world.SearchAsync(new() { ["target_id"] = "1" });
        var (_, one) = await world.GetAsync(ids[2]);
        var (unknown, unknownJson) = await world.GetAsync(999_999);
        await world.GetAsync(0);

        Assert.Equal(AuditWorld.Ids(page), ids);
        Assert.Equal(ids[2], one.GetProperty("data").GetProperty("id").GetInt64());
        Assert.False(unknown.IsError ?? false);
        Assert.Equal(JsonValueKind.Null, unknownJson.GetProperty("data").ValueKind);
        var entries = await world.CallEntriesAsync();
        var lists = entries.Select(e => (e.TargetId, Ids: JsonDocument.Parse(e.After!).RootElement.GetProperty("entry_ids").EnumerateArray().Select(x => x.GetInt64()).ToList())).ToList();
        Assert.Equal(ids, lists.Single(l => l.TargetId == "search_audit").Ids);
        Assert.Equal([ids[2]], lists.First(l => l.TargetId == "get_audit_entry").Ids);
        Assert.All(lists.Where(l => l.TargetId == "get_audit_entry").Skip(1), l => Assert.Empty(l.Ids));
    }

    [Fact]
    public async Task No_argument_value_is_in_a_call_entry_of_a_good_call_or_of_a_bad_argument()
    {
        await using var world = await AuditWorld.StartAsync();
        await world.SeedAsync(AuditWorld.Start.AddHours(-1), r => r.ActorId = "needle-actor");

        await world.SearchAsync(new() { ["actor_id"] = "needle-actor", ["correlation_id"] = "needle-corr", ["from"] = AuditWorld.Iso(AuditWorld.Start.AddDays(-2)) });
        var (bad, badJson) = await world.SearchAsync(new() { ["cursor"] = "needle-cursor", ["to"] = "needle-time" });
        var (_, badTime) = await world.SearchAsync(new() { ["from"] = "2026-12-29T10:00:00" });

        Assert.True(bad.IsError);
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Err(badJson));
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, Err(badTime));
        var entries = await world.CallEntriesAsync();
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e =>
        {
            var text = (e.After ?? string.Empty) + (e.Reason ?? string.Empty);
            Assert.DoesNotContain("needle", text, StringComparison.Ordinal);
            Assert.DoesNotContain("2026-12-29T10:00:00", text, StringComparison.Ordinal);
            Assert.Equal("mcp", e.Via);
        });
        Assert.Equal(2, entries.Count(e => e.Reason == AdminMcpErrorCodes.InvalidArgument));
        Assert.DoesNotContain("needle", badJson.GetRawText() + badTime.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_call_limit_applies_and_the_audit_tools_use_no_row_budget_entries()
    {
        await using var world = await AuditWorld.StartAsync(mcp: m =>
        {
            m.RateLimits.CallsPerMinute = 3;
            m.RateLimits.WriteCallsPerMinute = 1;
        });
        await world.SeedAsync(AuditWorld.Start.AddHours(-1));
        var post = () => world.Host.Server.SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = McpHost.Endpoint;
            c.Request.ContentType = "application/json";
            c.Request.Headers.Accept = "application/json, text/event-stream";
            c.Request.Headers.Authorization = "Bearer " + McpHost.Token;
            c.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}"""));
        });

        var codes = new List<int>();
        for (var i = 0; i < 6; i++)
        {
            codes.Add((await post()).Response.StatusCode);
        }

        Assert.Equal(429, codes[^1]);
        Assert.Contains(429, codes);
        world.Time.Advance(TimeSpan.FromMinutes(2));
        await world.Host.Services.GetRequiredService<McpAuditFlusher>().FlushAsync(all: false, CancellationToken.None);
        Assert.Empty(await TestTools.AuditAsync(world.Host, McpAuditActions.ToolRead));
    }
}
