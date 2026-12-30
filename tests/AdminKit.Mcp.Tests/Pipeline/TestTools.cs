using System.Text.Json;
using AdminKit.Audit;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tests.Pipeline;

/// <summary>Test tools of each kind and the helpers of the pipeline tests.</summary>
internal static class TestTools
{
    /// <summary>A read tool that returns the text of <paramref name="body"/>.</summary>
    public static AdminMcpToolRegistration Probe(Func<string> body, string name = "adminkit_probe", AdminMcpToolKind kind = AdminMcpToolKind.Read) =>
        AdminMcpToolRegistration.Create(() => AdminMcpResult.Ok(body()), name, "A test tool.", kind, kind == AdminMcpToolKind.Write ? (_, _) => ValueTask.FromResult(true) : null);

    /// <summary>An isolation with the pipeline filters of a host with default options.</summary>
    public static AdminMcpSessionIsolation Isolation(AdminMcpTools tools, ILogger<AdminMcpSessionIsolation> logger)
    {
        var options = new AdminMcpOptions();
        var time = TimeProvider.System;
        var filter = new AdminMcpCallFilter(tools, new McpCallLimits(options, time), new McpAuditBuffer(time), new McpAuditHealth(), time, NullLogger<AdminMcpCallFilter>.Instance);
        return new AdminMcpSessionIsolation(tools, filter, new AdminMcpListToolsFilter(tools), logger);
    }

    /// <summary>The tools of the pipeline host tests.</summary>
    public static void AddPipelineTools(IServiceCollection services, PipelineProbe probe)
    {
        services.AddSingleton(probe);
        services.AddSingleton(AdminMcpToolRegistration.Create(
            (RequestContext<CallToolRequestParams> r) => AdminMcpResult.Ok(Call(r).TokenId.ToString()),
            "t_read",
            "Reads nothing.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, int pageSize, CancellationToken ct) =>
            {
                var page = await Call(r).Rows.SearchAsync(Products(r), new AdminEntityQuery { PageSize = pageSize }, ct);
                return AdminMcpResult.Ok(page.Rows.Select(x => x.Id).ToList());
            },
            "t_search",
            "Searches products.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, string id, CancellationToken ct) =>
            {
                var row = await Call(r).Rows.FindAsync(Products(r), id, ct);
                return AdminMcpResult.Ok(row?.Values.Select(v => v?.ToString()).ToList());
            },
            "t_get",
            "Gets a product.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, string id, CancellationToken ct) =>
            {
                var row = await Call(r).Rows.RevealAsync(Products(r), id, ct);
                return AdminMcpResult.Ok(row?.Values.Select(v => v?.ToString()).ToList());
            },
            "t_reveal",
            "Reveals a product.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, string name, CancellationToken ct) =>
            {
                Interlocked.Increment(ref probe.Writes);
                var result = await Call(r).Writes.CreateAsync(Products(r), new Dictionary<string, object?> { ["name"] = name }, "by agent", ct);
                return AdminMcpResult.Ok(result.Id);
            },
            "t_write",
            "Creates a product.",
            AdminMcpToolKind.Write,
            (_, _) => ValueTask.FromResult(true)));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
            {
                Interlocked.Increment(ref probe.Writes);
                var result = await Call(r).Writes.CreateAsync(Products(r), new Dictionary<string, object?> { ["name"] = "flag" }, null, ct);
                return AdminMcpResult.Ok(result.Id);
            },
            "t_flag_write",
            "A create that the host allows only with AllowCreate() on products.",
            AdminMcpToolKind.Write,
            (c, _) => ValueTask.FromResult(c.Options.Entities.TryGetValue("products", out var e) && e.CanCreate)));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
            {
                Interlocked.Increment(ref probe.Writes);
                var result = await Call(r).Writes.CreateAsync(Products(r), new Dictionary<string, object?> { ["name"] = "wrong kind" }, null, ct);
                return AdminMcpResult.Ok(result.Id);
            },
            "t_write_as_read",
            "A write that is registered as a read by mistake.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
            {
                await r.Services!.GetRequiredService<IAdminAuthorization>().EnsurePermissionAsync("adminkit_mcp.tokens.manage", ct);
                return AdminMcpResult.Ok("exported");
            },
            "t_export",
            "Needs a sensitive permission.",
            AdminMcpToolKind.Read,
            (c, ct) => c.MayUseAsync("adminkit_mcp.tokens.manage", ct)));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            () => AdminMcpResult.Ok("never"),
            "t_no_permission",
            "Needs a permission that no admin has.",
            AdminMcpToolKind.Read,
            (c, ct) => c.MayUseAsync("entities.missing.read", ct)));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
            {
                var call = Call(r);
                var revealed = await call.Rows.RevealAsync(Products(r), "1", ct);
                var page = await call.Rows.SearchAsync(Products(r), new AdminEntityQuery { PageSize = 5 }, ct);
                return AdminMcpResult.Ok(page.Rows.Count + (revealed is null ? 0 : 1));
            },
            "t_reveal_and_search",
            "Reveals a row and searches.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            () => AdminMcpResult.Ok("hidden"),
            "t_write_hidden",
            "A write tool with no list rule.",
            AdminMcpToolKind.Write));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            () => AdminMcpResult.Ok("unlisted"),
            "t_unlisted",
            "A read tool whose rule hides it.",
            AdminMcpToolKind.Read,
            (_, _) => ValueTask.FromResult(false)));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
            {
                var page = await Call(r).AuditLog.ListAsync(new AdminAuditPageRequest(new AdminAuditFilter(), 5), ct);
                return AdminMcpResult.Ok(page.Items.Count);
            },
            "t_audit",
            "Reads the audit log.",
            AdminMcpToolKind.AuditRead));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            new Func<AdminMcpResult<string>>(() => throw new InvalidOperationException("connection password=hunter2 failed")),
            "t_throw",
            "Throws.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            new Func<RequestContext<CallToolRequestParams>, CancellationToken, Task<AdminMcpResult<int>>>(async (r, ct) =>
            {
                await Call(r).Rows.SearchAsync(Products(r), new AdminEntityQuery { PageSize = 20 }, ct);
                throw new InvalidOperationException("after the read");
            }),
            "t_read_then_fail",
            "Reads, then fails.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
            {
                probe.Started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return AdminMcpResult.Ok(0);
            },
            "t_wait",
            "Waits for the cancel.",
            AdminMcpToolKind.Read));
        services.AddSingleton(AdminMcpToolRegistration.Create(
            new Func<AdminMcpResult<int>>(() => throw new AdminForbiddenException("entities.products.export", AdminForbiddenReason.MfaRequired)),
            "t_forbidden",
            "Needs MFA.",
            AdminMcpToolKind.Read));
    }

    public static IAdminMcpCall Call(RequestContext<CallToolRequestParams> request) => request.Services!.GetRequiredService<IAdminMcpCall>();

    public static AdminEntity Products(RequestContext<CallToolRequestParams> request) =>
        request.Services!.GetRequiredService<AdminEntityCatalog>().Find("products")!;

    /// <summary>A pipeline host on <paramref name="time"/> with the shop entities, <paramref name="rows"/> products and the test tools.</summary>
    public static async Task<McpHost> StartAsync(ManualTime time, PipelineProbe probe, int rows = 30, Action<AdminMcpOptions>? mcp = null, Action<IServiceCollection>? services = null, bool productWrites = true)
    {
        var host = await McpHost.StartAsync(
            admin: k => k.AddShop(),
            mcp: m =>
            {
                if (productWrites)
                {
                    m.Entity("products", e => e.AllowCreate().AllowUpdate().RevealSensitive());
                }

                mcp?.Invoke(m);
            },
            services: s =>
            {
                s.AddSingleton<TimeProvider>(time);
                AddPipelineTools(s, probe);
                services?.Invoke(s);
            });
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        await db.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>().CreateTablesAsync();
        db.Products.AddRange(Enumerable.Range(1, rows).Select(i => new Product { Name = $"Product {i}", Secret = $"s{i}" }));
        await db.SaveChangesAsync();
        return host;
    }

    /// <summary>Calls a tool; the result content as JSON.</summary>
    public static async Task<(CallToolResult Result, JsonElement Json)> CallAsync(McpClient client, string tool, Dictionary<string, object?>? args = null, CancellationToken cancellationToken = default)
    {
        var result = await client.CallToolAsync(tool, args, cancellationToken: cancellationToken);
        var json = result.StructuredContent ?? JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text).RootElement;
        return (result, json);
    }

    /// <summary>The error code of a tool error.</summary>
    public static string? Code(JsonElement json) =>
        json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;

    /// <summary>A database trigger that refuses every audit insert of <paramref name="action"/> (a failing audit write).</summary>
    public static async Task FailAuditAsync(McpHost host, string action)
    {
        await using var db = await host.Services.GetRequiredService<Data.AdminDbContextFactory>().CreateAsync();
        var entity = db.Model.FindEntityType(typeof(AdminAuditEntryRow))!;
        var table = entity.GetTableName();
        var column = entity.FindProperty(nameof(AdminAuditEntryRow.Action))!.GetColumnName();
        // Test values only: the table and column names of the model and a constant action.
        var sql = $"CREATE TRIGGER test_fail_audit BEFORE INSERT ON \"{table}\" WHEN NEW.\"{column}\" = '{action}' BEGIN SELECT RAISE(ABORT, 'down'); END;";
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>The audit rows of an action.</summary>
    public static async Task<List<AdminAuditEntryRow>> AuditAsync(McpHost host, string action)
    {
        await using var db = await host.Services.GetRequiredService<Data.AdminDbContextFactory>().CreateAsync();
        return await db.AuditEntries.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.Id).ToListAsync();
    }
}

/// <summary>Counters of the pipeline test tools.</summary>
internal sealed class PipelineProbe
{
    public int Writes;

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
