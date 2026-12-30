using System.Net;
using System.Text;
using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tokens;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace AdminKit.Mcp.Tests.Pipeline;

/// <summary>The request pipeline on an in-process host with the SDK client (ADR-0024, amendment "request pipeline").</summary>
public sealed class PipelineHostTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 30, TimeSpan.Zero);

    [Fact]
    public async Task A_search_is_charged_with_the_returned_rows_and_aggregated_into_one_read_entry_after_the_minute()
    {
        var time = new ManualTime(Start);
        await using var host = await TestTools.StartAsync(time, new PipelineProbe(), rows: 3);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await TestTools.CallAsync(client, "t_search", new() { ["pageSize"] = 20 });
        await TestTools.CallAsync(client, "t_search", new() { ["pageSize"] = 20 });
        await TestTools.CallAsync(client, "t_read");

        Assert.False(result.IsError ?? false);
        Assert.Equal(3, json.GetProperty("data").GetArrayLength());
        Assert.Equal(AdminMcpResult.Notice, json.GetProperty("notice").GetString());
        Assert.Equal(6, host.Services.GetRequiredService<McpRowBudget>().Used(host.Probe.TokenId, "products"));

        await Flusher(host).FlushAsync(all: false, CancellationToken.None);
        Assert.Empty(await TestTools.AuditAsync(host, McpAuditActions.ToolRead));
        time.Advance(TimeSpan.FromMinutes(1));
        await Flusher(host).FlushAsync(all: false, CancellationToken.None);

        var entries = await TestTools.AuditAsync(host, McpAuditActions.ToolRead);
        Assert.Equal(2, entries.Count);
        var search = entries.Single(e => e.TargetId == "t_search");
        using var after = JsonDocument.Parse(search.After!);
        Assert.Equal(2, after.RootElement.GetProperty("calls").GetInt32());
        Assert.Equal(6, after.RootElement.GetProperty("rows").GetInt32());
        Assert.Equal(3, after.RootElement.GetProperty("row_ids").GetArrayLength());
        Assert.Equal(host.Probe.TokenId.ToString(), after.RootElement.GetProperty("tid").GetString());
        Assert.Equal("products", after.RootElement.GetProperty("entity").GetString());
        Assert.Equal("mcp", search.Via);
        Assert.Equal(host.Probe.AdminId.ToString(), search.ActorId);
    }

    [Fact]
    public async Task The_host_stop_writes_the_current_minute()
    {
        var time = new ManualTime(Start);
        var host = await TestTools.StartAsync(time, new PipelineProbe(), rows: 1);
        var services = host.Services;
        await using (var client = await host.McpClientAsync(McpHost.Endpoint))
        {
            await TestTools.CallAsync(client, "t_read");
        }

        await host.App.StopAsync();

        Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolRead));
        await host.DisposeAsync();
        GC.KeepAlive(services);
    }

    [Fact]
    public async Task A_page_size_above_50_is_a_service_error_and_a_failed_entry()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 1);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await TestTools.CallAsync(client, "t_search", new() { ["pageSize"] = 51 });

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, TestTools.Code(json));
        var failed = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolCall));
        Assert.Equal("failed", failed.Outcome.ToString());
        Assert.Equal(AdminMcpErrorCodes.ServiceError, failed.Reason);
    }

    [Fact]
    public async Task A_failure_after_the_read_still_charges_the_rows_that_the_service_returned()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 4);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, _) = await TestTools.CallAsync(client, "t_read_then_fail");

        Assert.True(result.IsError);
        Assert.Equal(4, host.Services.GetRequiredService<McpRowBudget>().Used(host.Probe.TokenId, "products"));
    }

    [Fact]
    public async Task The_budget_refusal_has_rows_left_and_retry_at()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 60, mcp: m => m.RowBudgetPerHour = 50);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        await TestTools.CallAsync(client, "t_search", new() { ["pageSize"] = 40 });
        var (result, json) = await TestTools.CallAsync(client, "t_search", new() { ["pageSize"] = 20 });

        Assert.True(result.IsError);
        var error = json.GetProperty("error");
        Assert.Equal(AdminMcpErrorCodes.RowBudgetExceeded, error.GetProperty("code").GetString());
        Assert.Equal(10, error.GetProperty("rows_left").GetInt32());
        Assert.Equal("2026-12-30T11:01:00Z", error.GetProperty("retry_at").GetString());
        Assert.Equal(json.GetRawText(), JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)result.Content[0]).Text).RootElement.GetRawText());
    }

    [Fact]
    public async Task A_thrown_exception_with_a_secret_in_its_message_gives_the_general_text_only()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 0);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await TestTools.CallAsync(client, "t_throw");

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, TestTools.Code(json));
        Assert.DoesNotContain("hunter2", json.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", ((ModelContextProtocol.Protocol.TextContentBlock)result.Content[0]).Text, StringComparison.Ordinal);
        var failed = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolCall));
        Assert.DoesNotContain("hunter2", failed.After ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_MFA_refusal_maps_to_mfa_required()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 0);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (_, json) = await TestTools.CallAsync(client, "t_forbidden");

        Assert.Equal(AdminMcpErrorCodes.MfaRequired, TestTools.Code(json));
    }

    [Fact]
    public async Task A_read_only_token_does_not_see_write_tools_and_a_write_or_a_reveal_is_refused()
    {
        var probe = new PipelineProbe();
        await using var host = await TestTools.StartAsync(new ManualTime(Start), probe, rows: 1);
        await using var readOnly = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);
        await using var full = await host.McpClientAsync(McpHost.Endpoint);

        var roTools = (await readOnly.ListToolsAsync()).Select(t => t.Name).ToList();
        var fullTools = (await full.ListToolsAsync()).Select(t => t.Name).ToList();
        var (_, write) = await TestTools.CallAsync(readOnly, "t_write", new() { ["name"] = "x" });
        var (_, reveal) = await TestTools.CallAsync(readOnly, "t_reveal", new() { ["id"] = "1" });

        Assert.DoesNotContain("t_write", roTools);
        Assert.Contains("t_write", fullTools);
        Assert.DoesNotContain("t_write_hidden", fullTools);
        Assert.DoesNotContain("t_unlisted", fullTools);
        Assert.Contains("t_read", roTools);
        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, TestTools.Code(write));
        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, TestTools.Code(reveal));
        Assert.Equal(0, probe.Writes);
        Assert.All((await full.ListToolsAsync()).Select(t => t.Description), d => Assert.EndsWith(AdminMcpToolRegistration.Notice, d, StringComparison.Ordinal));
        Assert.Equal(2, (await TestTools.AuditAsync(host, McpAuditActions.ToolCall)).Count(e => e.Reason == AdminMcpErrorCodes.ReadOnlyToken));
    }

    [Fact]
    public async Task A_write_writes_a_call_entry_that_shares_the_trace_ID_with_the_write_entry_both_via_mcp()
    {
        var probe = new PipelineProbe();
        await using var host = await TestTools.StartAsync(new ManualTime(Start), probe, rows: 0, services: s => s.AddScoped<IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await TestTools.CallAsync(client, "t_write", new() { ["name"] = "New" });

        Assert.False(result.IsError ?? false, json.GetRawText());
        var call = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolCall));
        var create = (await TestTools.AuditAsync(host, "entities.products.create")).Last();
        Assert.Equal(call.CorrelationId, create.CorrelationId);
        Assert.Equal("mcp", call.Via);
        Assert.Equal("mcp", create.Via);
        Assert.Equal("t_write", call.TargetId);
    }

    [Fact]
    public async Task The_write_limit_is_a_rate_limited_tool_error_in_the_denied_aggregate()
    {
        var probe = new PipelineProbe();
        var time = new ManualTime(Start);
        await using var host = await TestTools.StartAsync(time, probe, rows: 0, mcp: m => m.RateLimits.WriteCallsPerMinute = 1, services: s => s.AddScoped<IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        await TestTools.CallAsync(client, "t_write", new() { ["name"] = "a" });
        var (result, json) = await TestTools.CallAsync(client, "t_write", new() { ["name"] = "b" });

        Assert.True(result.IsError);
        Assert.Equal(AdminMcpErrorCodes.RateLimited, TestTools.Code(json));
        Assert.Equal(61, json.GetProperty("error").GetProperty("retry_after_seconds").GetInt32());
        Assert.Equal(1, probe.Writes);
        Assert.DoesNotContain(await TestTools.AuditAsync(host, McpAuditActions.ToolCall), e => e.Reason == AdminMcpErrorCodes.RateLimited);

        time.Advance(TimeSpan.FromMinutes(1));
        await Flusher(host).FlushAsync(all: false, CancellationToken.None);
        var denied = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolDenied));
        using var after = JsonDocument.Parse(denied.After!);
        Assert.Equal(1, after.RootElement.GetProperty("tool_errors").GetInt32());
        Assert.Equal(0, after.RootElement.GetProperty("http_429").GetInt32());
    }

    [Fact]
    public async Task The_call_limit_answers_429_before_the_handler_with_a_JSON_RPC_body_and_one_denied_entry()
    {
        var time = new ManualTime(Start);
        await using var host = await TestTools.StartAsync(time, new PipelineProbe(), rows: 0, mcp: m =>
        {
            m.RateLimits.CallsPerMinute = 2;
            m.RateLimits.WriteCallsPerMinute = 1;
        });

        var first = await PostAsync(host);
        var second = await PostAsync(host);
        var third = await PostAsync(host);
        var fourth = await PostAsync(host);

        Assert.Equal(StatusCodes.Status200OK, first.Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, second.Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, third.Response.StatusCode);
        Assert.Equal("61", third.Response.Headers.RetryAfter.ToString());
        using var body = JsonDocument.Parse(await new StreamReader(third.Response.Body).ReadToEndAsync());
        Assert.Equal("rate_limited", body.RootElement.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(-32000, body.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(61, body.RootElement.GetProperty("error").GetProperty("data").GetProperty("retry_after_seconds").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("id").ValueKind);
        Assert.Equal(StatusCodes.Status429TooManyRequests, fourth.Response.StatusCode);

        time.Advance(TimeSpan.FromMinutes(1));
        await Flusher(host).FlushAsync(all: false, CancellationToken.None);
        var denied = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolDenied));
        using var after = JsonDocument.Parse(denied.After!);
        Assert.Equal(2, after.RootElement.GetProperty("http_429").GetInt32());
        Assert.Equal("rate_limited", denied.Reason);
    }

    [Fact]
    public async Task A_call_of_an_unknown_tool_is_one_aggregate_entry_with_the_fixed_tool_and_the_same_protocol_error()
    {
        var time = new ManualTime(Start);
        await using var host = await TestTools.StartAsync(time, new PipelineProbe(), rows: 0);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var first = await Assert.ThrowsAnyAsync<McpProtocolException>(() => client.CallToolAsync("secret_probe_name_1").AsTask());
        for (var i = 2; i <= 5; i++)
        {
            await Assert.ThrowsAnyAsync<McpProtocolException>(() => client.CallToolAsync("secret_probe_name_" + i).AsTask());
        }

        Assert.Equal(McpErrorCode.InvalidParams, first.ErrorCode);
        Assert.Contains("Unknown tool", first.Message, StringComparison.Ordinal);
        Assert.Empty(await TestTools.AuditAsync(host, McpAuditActions.ToolUnknown));
        time.Advance(TimeSpan.FromMinutes(1));
        await Flusher(host).FlushAsync(all: false, CancellationToken.None);

        var entry = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolUnknown));
        Assert.Equal("failed", entry.Outcome.ToString());
        Assert.Equal("unknown_tool", entry.Reason);
        Assert.Equal("unknown", entry.TargetId);
        using var after = JsonDocument.Parse(entry.After!);
        Assert.Equal("unknown", after.RootElement.GetProperty("tool").GetString());
        Assert.Equal(5, after.RootElement.GetProperty("calls").GetInt32());
        Assert.NotEqual(Guid.Empty.ToString(), after.RootElement.GetProperty("tid").GetString());
        await using var db = await host.Services.GetRequiredService<Data.AdminDbContextFactory>().CreateAsync();
        foreach (var row in await db.AuditEntries.AsNoTracking().ToListAsync())
        {
            Assert.DoesNotContain("secret_probe_name", string.Join('|', row.TargetId, row.Before, row.After, row.Reason), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_call_of_an_unknown_tool_uses_a_slot_of_the_call_limit()
    {
        var time = new ManualTime(Start);
        await using var host = await TestTools.StartAsync(time, new PipelineProbe(), rows: 0, mcp: m =>
        {
            m.RateLimits.CallsPerMinute = 2;
            m.RateLimits.WriteCallsPerMinute = 1;
        });
        const string body = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"nope","arguments":{}}}""";

        var first = await PostAsync(host, body);
        var second = await PostAsync(host, body);
        var third = await PostAsync(host, body);

        Assert.Equal(StatusCodes.Status200OK, first.Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, second.Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, third.Response.StatusCode);
        Assert.Contains("Unknown tool", await new StreamReader(first.Response.Body).ReadToEndAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_audit_count_of_an_unknown_tool_does_not_change_the_protocol_error()
    {
        var broken = false;
        await using var host = await TestTools.StartAsync(
            new ManualTime(Start),
            new PipelineProbe(),
            rows: 0,
            services: s =>
            {
                var original = s.Last(d => d.ServiceType == typeof(IAdminContext)).ImplementationFactory!;
                s.AddScoped<IAdminContext>(sp => broken ? throw new InvalidOperationException("down") : (IAdminContext)original(sp));
            });
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        broken = true;

        var refused = await Assert.ThrowsAnyAsync<McpProtocolException>(() => client.CallToolAsync("nope").AsTask());

        Assert.Equal(McpErrorCode.InvalidParams, refused.ErrorCode);
        Assert.Contains("Unknown tool", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_revoked_in_the_database_inside_the_cache_window_still_reads_but_cannot_write_or_reveal()
    {
        var probe = new PipelineProbe();
        await using var host = await TestTools.StartAsync(new ManualTime(Start), probe, rows: 1, services: s => s.AddScoped<IMcpTokenCheck, RevokedCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (read, _) = await TestTools.CallAsync(client, "t_get", new() { ["id"] = "1" });
        var (_, write) = await TestTools.CallAsync(client, "t_write", new() { ["name"] = "x" });
        var (_, reveal) = await TestTools.CallAsync(client, "t_reveal", new() { ["id"] = "1" });

        Assert.False(read.IsError ?? false);
        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, TestTools.Code(write));
        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, TestTools.Code(reveal));
        Assert.Equal(0, probe.Writes);

        // One entry: the second refusal in the same minute is de-duplicated, as for the authenticator.
        var rejected = Assert.Single(await TestTools.AuditAsync(host, McpRejectedAudit.Action));
        Assert.Equal("admin", rejected.TargetType);
        Assert.Equal(host.Probe.AdminId.ToString(), rejected.TargetId);
        using var after = JsonDocument.Parse(rejected.After!);
        Assert.Equal(["Id", "Prefix", "Reason"], after.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(McpTokenReasons.Revoked, after.RootElement.GetProperty("Reason").GetString());
        Assert.Equal(JsonValueKind.Null, after.RootElement.GetProperty("Prefix").ValueKind);
    }

    [Fact]
    public async Task A_reveal_shows_the_value_and_writes_its_own_entry_and_a_failing_entry_gives_no_data()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 1, services: s => s.AddScoped<IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (ok, okJson) = await TestTools.CallAsync(client, "t_reveal", new() { ["id"] = "1" });
        await TestTools.FailAuditAsync(host, McpAuditActions.RowReveal);
        var (bad, badJson) = await TestTools.CallAsync(client, "t_reveal", new() { ["id"] = "1" });

        Assert.False(ok.IsError ?? false);
        Assert.Contains("s1", okJson.GetRawText(), StringComparison.Ordinal);
        var reveal = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.RowReveal));
        Assert.Equal("entities.products", reveal.TargetType);
        Assert.Equal("1", reveal.TargetId);
        Assert.DoesNotContain("s1", reveal.After!, StringComparison.Ordinal);
        Assert.True(bad.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, TestTools.Code(badJson));
        Assert.DoesNotContain("s1", badJson.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_audit_read_writes_one_call_entry_with_the_entry_IDs()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 0, services: s => s.AddScoped<IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);
        var (failed, _) = await TestTools.CallAsync(client, "t_throw");

        var (result, json) = await TestTools.CallAsync(client, "t_audit");

        Assert.True(failed.IsError);
        Assert.False(result.IsError ?? false);
        Assert.True(json.GetProperty("data").GetInt32() >= 1);
        var entries = await TestTools.AuditAsync(host, McpAuditActions.ToolCall);
        var read = entries.Single(e => e.TargetId == "t_audit");
        using var after = JsonDocument.Parse(read.After!);
        Assert.Contains(entries.Single(e => e.TargetId == "t_throw").Id, after.RootElement.GetProperty("entry_ids").EnumerateArray().Select(e => e.GetInt64()));
    }

    [Fact]
    public async Task A_read_while_a_minute_is_overdue_is_refused_and_a_write_still_runs()
    {
        var probe = new PipelineProbe();
        var time = new ManualTime(Start);
        await using var host = await TestTools.StartAsync(time, probe, rows: 0, services: s =>
        {
            s.AddScoped<IMcpTokenCheck, PassingCheck>();
            s.AddSingleton<IMcpAuditSink, DownSink>();
        });
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await TestTools.CallAsync(client, "t_read");

        time.Advance(TimeSpan.FromSeconds(91));
        await Flusher(host).FlushAsync(all: false, CancellationToken.None);
        var (read, readJson) = await TestTools.CallAsync(client, "t_read");
        var (write, _) = await TestTools.CallAsync(client, "t_write", new() { ["name"] = "w" });

        Assert.True(read.IsError);
        Assert.Equal(AdminMcpErrorCodes.ServiceError, TestTools.Code(readJson));
        Assert.False(write.IsError ?? false);
        Assert.Equal(1, probe.Writes);
    }

    [Fact]
    public async Task A_canceled_call_settles_its_lease_writes_a_failed_entry_and_is_thrown_again()
    {
        var probe = new PipelineProbe();
        await using var host = await TestTools.StartAsync(new ManualTime(Start), probe, rows: 0);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        using var cancel = new CancellationTokenSource();

        var call = TestTools.CallAsync(client, "t_wait", cancellationToken: cancel.Token);
        await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);

        var entry = await WaitForAsync(async () => (await TestTools.AuditAsync(host, McpAuditActions.ToolCall)).SingleOrDefault(e => e.TargetId == "t_wait"));
        Assert.Equal("canceled", entry.Reason);
    }

    [Fact]
    public async Task A_principal_without_a_token_ID_is_refused_before_the_handler()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 0, services: s => s.AddScoped<IAdminMcpTokenAuthenticator, NoTidAuthenticator>());

        var context = await PostAsync(host);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task A_hidden_tool_called_by_name_is_refused_before_the_re_check_and_the_tool()
    {
        var probe = new PipelineProbe();
        await using var host = await TestTools.StartAsync(new ManualTime(Start), probe, rows: 0, services: s => s.AddScoped<IMcpTokenCheck, RevokedCheck>(), productWrites: false);
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await using var readOnly = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).ToList();
        var (_, flags) = await TestTools.CallAsync(client, "t_flag_write");
        var (_, hidden) = await TestTools.CallAsync(client, "t_write_hidden");
        var (_, unlisted) = await TestTools.CallAsync(client, "t_unlisted");
        var (_, ro) = await TestTools.CallAsync(readOnly, "t_flag_write");

        Assert.DoesNotContain("t_flag_write", listed);
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, TestTools.Code(flags));
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, TestTools.Code(hidden));
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, TestTools.Code(unlisted));
        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, TestTools.Code(ro));
        Assert.Equal(0, probe.Writes);

        // Refused before the database re-check: the revoked check would write token.rejected.
        Assert.Empty(await TestTools.AuditAsync(host, McpRejectedAudit.Action));
    }

    [Fact]
    public async Task The_list_rule_shows_a_tool_when_only_the_MFA_window_is_missing_and_hides_it_without_the_permission()
    {
        await using var host = await TestTools.StartAsync(new ManualTime(Start), new PipelineProbe(), rows: 0);
        await using var noMfa = await host.McpClientAsync(McpHost.Endpoint);
        await using var mfa = await host.McpClientAsync(McpHost.Endpoint, McpHost.MfaToken);

        var listed = (await noMfa.ListToolsAsync()).Select(t => t.Name).ToList();
        var (_, export) = await TestTools.CallAsync(noMfa, "t_export");
        var (ok, okJson) = await TestTools.CallAsync(mfa, "t_export");
        var (_, missing) = await TestTools.CallAsync(noMfa, "t_no_permission");

        Assert.Contains("t_export", listed);
        Assert.DoesNotContain("t_no_permission", listed);
        Assert.Equal(AdminMcpErrorCodes.MfaRequired, TestTools.Code(export));
        Assert.False(ok.IsError ?? false, okJson.GetRawText());
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, TestTools.Code(missing));
        var refused = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolCall), e => e.TargetId == "t_no_permission");
        Assert.Equal("failed", refused.Outcome.ToString());
        Assert.Equal(AdminMcpErrorCodes.ToolUnavailable, refused.Reason);
    }

    [Fact]
    public async Task A_host_that_allows_the_write_lists_and_runs_the_tool()
    {
        var probe = new PipelineProbe();
        await using var host = await TestTools.StartAsync(new ManualTime(Start), probe, rows: 0, services: s => s.AddScoped<IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).ToList();
        var (result, json) = await TestTools.CallAsync(client, "t_flag_write");

        Assert.Contains("t_flag_write", listed);
        Assert.False(result.IsError ?? false, json.GetRawText());
        Assert.Equal(1, probe.Writes);
    }

    [Fact]
    public async Task A_write_in_a_tool_registered_as_a_read_fails_closed_at_run_time()
    {
        var probe = new PipelineProbe();
        await using var host = await TestTools.StartAsync(new ManualTime(Start), probe, rows: 0, services: s => s.AddScoped<IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        await using var readOnly = await host.McpClientAsync(McpHost.Endpoint, McpHost.ReadOnlyToken);

        var (_, full) = await TestTools.CallAsync(client, "t_write_as_read");
        var (_, ro) = await TestTools.CallAsync(readOnly, "t_write_as_read");

        Assert.Equal(AdminMcpErrorCodes.ServiceError, TestTools.Code(full));
        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, TestTools.Code(ro));
        Assert.Empty(await TestTools.AuditAsync(host, "entities.products.create"));
    }

    [Fact]
    public async Task The_rows_of_a_call_that_also_reveals_go_to_the_aggregate_without_the_revealed_row()
    {
        var time = new ManualTime(Start);
        await using var host = await TestTools.StartAsync(time, new PipelineProbe(), rows: 3, services: s => s.AddScoped<IMcpTokenCheck, PassingCheck>());
        await using var client = await host.McpClientAsync(McpHost.Endpoint);

        var (result, json) = await TestTools.CallAsync(client, "t_reveal_and_search");
        time.Advance(TimeSpan.FromMinutes(1));
        await Flusher(host).FlushAsync(all: false, CancellationToken.None);

        Assert.False(result.IsError ?? false, json.GetRawText());
        Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.RowReveal));
        var read = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ToolRead));
        using var after = JsonDocument.Parse(read.After!);
        Assert.Equal(3, after.RootElement.GetProperty("rows").GetInt32());
        Assert.Equal(["1", "2", "3"], after.RootElement.GetProperty("row_ids").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(1, after.RootElement.GetProperty("calls").GetInt32());
    }

    [Fact]
    public async Task A_poison_bucket_is_dropped_through_the_read_gate_and_reads_open_again_without_a_restart()
    {
        var time = new ManualTime(Start);
        var poison = new PoisonSink();
        await using var host = await TestTools.StartAsync(time, new PipelineProbe(), rows: 0, services: s =>
        {
            s.AddSingleton(poison);
            s.AddSingleton<IMcpAuditSink>(sp => new PoisonSinkAdapter(ActivatorUtilities.CreateInstance<McpAuditSink>(sp), sp.GetRequiredService<PoisonSink>()));
        });
        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        poison.Token = host.Probe.TokenId;

        // The only read bucket fails for good (as a value that the database refuses).
        await TestTools.CallAsync(client, "t_read");
        time.Advance(TimeSpan.FromMinutes(1));
        await Flusher(host).FlushAsync(all: false, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(61));

        var refused = 0;
        for (var tick = 0; tick < McpAuditFlusher.PoisonTicks + 1; tick++)
        {
            // While the gate is on, the agent's read is refused; its own failed entry shows that the database works.
            var (gated, gatedJson) = await TestTools.CallAsync(client, "t_read");
            if (TestTools.Code(gatedJson) == AdminMcpErrorCodes.ServiceError)
            {
                refused++;
            }

            await Flusher(host).FlushAsync(all: false, CancellationToken.None);
            time.Advance(TimeSpan.FromSeconds(5));
            GC.KeepAlive(gated);
        }

        poison.Token = null;
        var (open, openJson) = await TestTools.CallAsync(client, "t_read");

        Assert.InRange(refused, 1, McpAuditFlusher.PoisonTicks);
        Assert.False(open.IsError ?? false, openJson.GetRawText());
        var lost = Assert.Single(await TestTools.AuditAsync(host, McpAuditActions.ReadLost));
        using var after = JsonDocument.Parse(lost.After!);
        Assert.Equal(1, after.RootElement.GetProperty("buckets").GetInt32());
        Assert.False(host.Services.GetRequiredService<McpAuditBuffer>().Overdue);
    }

    private static McpAuditFlusher Flusher(McpHost host) => host.Services.GetRequiredService<McpAuditFlusher>();

    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> read)
        where T : class
    {
        for (var i = 0; i < 100; i++)
        {
            if (await read() is { } value)
            {
                return value;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The value did not show.");
    }

    private static Task<HttpContext> PostAsync(McpHost host, string body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""")
    {
        return host.Server.SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = McpHost.Endpoint;
            c.Request.ContentType = "application/json";
            c.Request.Headers.Accept = "application/json, text/event-stream";
            c.Request.Headers.Authorization = "Bearer " + McpHost.Token;
            c.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
            c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        });
    }

    private sealed class PassingCheck : IMcpTokenCheck
    {
        public Task<McpTokenRefusal?> CheckAsync(System.Security.Claims.ClaimsPrincipal user, McpTokenUse use, CancellationToken cancellationToken) =>
            Task.FromResult<McpTokenRefusal?>(null);
    }

    private sealed class RevokedCheck : IMcpTokenCheck
    {
        public Task<McpTokenRefusal?> CheckAsync(System.Security.Claims.ClaimsPrincipal user, McpTokenUse use, CancellationToken cancellationToken) =>
            Task.FromResult<McpTokenRefusal?>(McpTokenRefusal.Revoked);
    }

    private sealed class PoisonSink
    {
        public Guid? Token { get; set; }
    }

    private sealed class PoisonSinkAdapter(IMcpAuditSink inner, PoisonSink poison) : IMcpAuditSink
    {
        public Task WriteAsync(AdminActor actor, AdminAuditEntry entry, IPAddress? ip, string correlationId, CancellationToken cancellationToken) =>
            entry.After is McpReadAfter read && read.Tid == poison.Token
                ? throw new TimeoutException("The database refuses this value.")
                : inner.WriteAsync(actor, entry, ip, correlationId, cancellationToken);
    }

    private sealed class DownSink : IMcpAuditSink
    {
        public Task WriteAsync(AdminActor actor, AdminAuditEntry entry, IPAddress? ip, string correlationId, CancellationToken cancellationToken) =>
            throw new TimeoutException("The database did not answer.");
    }

    private sealed class NoTidAuthenticator : IAdminMcpTokenAuthenticator
    {
        public Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken)
        {
            var probe = context.RequestServices.GetRequiredService<Probe>();
            var identity = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, probe.AdminId.ToString())], "AdminKit");
            return Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.Success(
                new Microsoft.AspNetCore.Authentication.AuthenticationTicket(new System.Security.Claims.ClaimsPrincipal(identity), AdminMcpAuthentication.Scheme)));
        }
    }
}
