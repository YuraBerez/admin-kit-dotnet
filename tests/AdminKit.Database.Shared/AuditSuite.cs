using System.Data.Common;
using System.Net;
using AdminKit.Audit;
using AdminKit.Data;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Database.Tests;

/// <summary>The audit log on one provider: writer, guard, checks, paging, IP filters and retention.</summary>
public abstract class AuditSuite(IAdminDatabase database)
{
    private static readonly AdminActor Actor = AdminActor.System("test");

    [Fact]
    public async Task Writer_gets_increasing_ids_and_the_database_time()
    {
        using var host = await DatabaseHost.CreateAsync(database);

        var (first, second) = await host.InUnitAsync(async (_, ct) =>
            (await WriteAsync(host, "tests.first", null, ct), await WriteAsync(host, "tests.second", null, ct)));

        Assert.True(second > first);
        await using var context = await host.ContextAsync();
        var time = await context.AuditEntries.Where(e => e.Id == first).Select(e => e.OccurredAt).SingleAsync();
        Assert.InRange(time, DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddMinutes(2));
    }

    [Fact]
    public async Task Update_and_delete_of_a_new_entry_are_refused_by_the_guard()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var id = await host.InUnitAsync((_, ct) => WriteAsync(host, "tests.guard", null, ct));

        var update = await Assert.ThrowsAnyAsync<DbException>(() => host.InUnitAsync((c, ct) =>
            c.AuditEntries.Where(e => e.Id == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Reason, "changed"), ct)));
        var delete = await Assert.ThrowsAnyAsync<DbException>(() => host.InUnitAsync((c, ct) =>
            c.AuditEntries.Where(e => e.Id == id).ExecuteDeleteAsync(ct)));

        Assert.Equal(AdminDbError.Guard, AdminDbErrors.Classify(update));
        Assert.Equal(AdminDbError.Guard, AdminDbErrors.Classify(delete, delete: true));
        await using var context = await host.ContextAsync();
        Assert.Null(await context.AuditEntries.Where(e => e.Id == id).Select(e => e.Reason).SingleAsync());
    }

    [Theory]
    [InlineData("Tests.upper", null)]
    [InlineData("single", null)]
    [InlineData("tests.bad-char", null)]
    [InlineData("tests.ok", "not json")]
    public async Task Database_checks_refuse_a_row_that_skips_the_writer(string action, string? before)
    {
        using var host = await DatabaseHost.CreateAsync(database);

        await Assert.ThrowsAsync<DbUpdateException>(() => host.InUnitAsync(async (c, ct) =>
        {
            c.AuditEntries.Add(new AdminAuditEntryRow
            {
                ActorKind = "system",
                ActorId = "system:test",
                ActorName = "test",
                Action = action,
                Module = "tests",
                TargetType = "test",
                Outcome = "succeeded",
                CorrelationId = "c",
                Before = before,
            });
            return await c.SaveChangesAsync(ct);
        }));
    }

    [Fact]
    public async Task Paging_with_the_cursor_returns_every_entry_once_newest_first()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var ids = new List<long>();
        for (var unit = 0; unit < 3; unit++)
        {
            // Entries of one unit can have the same time (PostgreSQL); the ID breaks the tie.
            ids.AddRange(await host.InUnitAsync(async (_, ct) =>
                new[] { await WriteAsync(host, "tests.page", null, ct), await WriteAsync(host, "tests.page", null, ct), await WriteAsync(host, "tests.page", null, ct) }));
        }

        var seen = new List<long>();
        AdminAuditCursor? cursor = null;
        await using var context = await host.ContextAsync();
        while (true)
        {
            var request = new AdminAuditPageRequest(new AdminAuditFilter(), 4, cursor);
            var page = await AdminAuditReader.PageQuery(context, request, DateTimeOffset.UtcNow).Take(4).ToListAsync();
            seen.AddRange(page.Select(r => r.Id));
            if (page.Count < 4)
            {
                break;
            }

            cursor = new AdminAuditCursor(page[^1].OccurredAt, page[^1].Id);
        }

        Assert.Equal(ids.OrderDescending(), seen);

        var oldest = await context.AuditEntries.Where(e => e.Id == ids.Min()).Select(e => new AdminAuditCursor(e.OccurredAt, e.Id)).SingleAsync();
        var request2 = new AdminAuditPageRequest(new AdminAuditFilter(), 20, oldest, AdminAuditDirection.Newer);
        var newer = await AdminAuditReader.PageQuery(context, request2, DateTimeOffset.UtcNow).Take(20).ToListAsync();
        Assert.Equal(ids.Order().Skip(1), newer.Select(r => r.Id));
    }

    [Theory]
    [InlineData("203.0.113.7", new[] { "v4" })]
    [InlineData("203.0.113.0/24", new[] { "v4", "mapped" })]
    [InlineData("203.0.113.9", new[] { "mapped" })]
    [InlineData("::ffff:203.0.113.9", new[] { "mapped" })]
    [InlineData("198.51.0.0/16", new[] { "other" })]
    [InlineData("2001:db8::/32", new[] { "v6" })]
    [InlineData("2001:db8::1", new[] { "v6" })]
    [InlineData("0.0.0.0/0", new[] { "v4", "mapped", "other" })]
    public async Task Ip_filter_finds_addresses_and_networks(string filter, string[] expected)
    {
        using var host = await DatabaseHost.CreateAsync(database);
        await host.InUnitAsync(async (_, ct) =>
        {
            await WriteAsync(host, "tests.v4", IPAddress.Parse("203.0.113.7"), ct);
            await WriteAsync(host, "tests.mapped", IPAddress.Parse("::ffff:203.0.113.9"), ct);
            await WriteAsync(host, "tests.other", IPAddress.Parse("198.51.100.1"), ct);
            await WriteAsync(host, "tests.v6", IPAddress.Parse("2001:db8::1"), ct);
            return await WriteAsync(host, "tests.none", null, ct);
        });

        await using var context = await host.ContextAsync();
        var request = new AdminAuditPageRequest(new AdminAuditFilter { Ip = AdminAuditIpFilter.Parse(filter) }, 100);
        var rows = await AdminAuditReader.PageQuery(context, request, DateTimeOffset.UtcNow).ToListAsync();

        Assert.Equal(expected.Order(), rows.Select(r => r.Action["tests.".Length..]).Order());
        Assert.All(rows.Where(r => r.Action == "tests.mapped"), r => Assert.Equal(IPAddress.Parse("203.0.113.9"), r.Ip));
    }

    [Fact]
    public async Task Retention_with_no_old_entry_deletes_nothing_and_writes_no_entry()
    {
        using var host = await DatabaseHost.CreateAsync(database, o => o.Audit.RetentionDays = AdminAuditOptions.MinimumRetentionDays);
        await host.InUnitAsync((_, ct) => WriteAsync(host, "tests.keep", null, ct));

        Assert.True(await host.Get<AdminAuditRetentionService>().RunOnceAsync(CancellationToken.None));

        await using var context = await host.ContextAsync();
        Assert.Equal(["tests.keep"], await context.AuditEntries.Select(e => e.Action).ToListAsync());
    }

    [Fact]
    public async Task Retention_cutoff_is_the_database_time_minus_the_days()
    {
        using var host = await DatabaseHost.CreateAsync(database);

        var cutoff = await host.InUnitAsync((c, ct) => c.Dialect.AuditCutoffAsync(c, 90, ct));

        Assert.InRange(cutoff, DateTimeOffset.UtcNow.AddDays(-90).AddMinutes(-2), DateTimeOffset.UtcNow.AddDays(-90).AddMinutes(2));
    }

    [Fact]
    public async Task Via_column_stores_the_channel_filters_and_is_null_for_the_ui()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var (ui, mcp) = await host.InUnitAsync(async (_, ct) =>
        {
            var writer = host.Get<AdminAuditWriter>();
            var uiId = await WriteAsync(host, "tests.ui", null, ct);
            var mcpId = await writer.WriteAsync(Actor, new AdminAuditEntry("tests.mcp", "test", TargetId: null), null, "correlation", attemptId: null, AdminAuditValues.ViaMcp, ct);
            return (uiId, mcpId);
        });

        await using var context = await host.ContextAsync();
        Assert.Null(await context.AuditEntries.Where(e => e.Id == ui).Select(e => e.Via).SingleAsync());
        Assert.Equal("mcp", await context.AuditEntries.Where(e => e.Id == mcp).Select(e => e.Via).SingleAsync());

        var request = new AdminAuditPageRequest(new AdminAuditFilter { Via = "mcp" }, 100);
        var rows = await AdminAuditReader.PageQuery(context, request, DateTimeOffset.UtcNow).ToListAsync();
        var row = Assert.Single(rows);
        Assert.Equal((mcp, "mcp"), (row.Id, row.Via));
        Assert.Equal("mcp", row.ToItem(DateTimeOffset.UtcNow).Via);
    }

    [Fact]
    public async Task The_log_stores_via_for_a_token_principal_also_with_a_decorated_context_and_not_for_a_forged_claim()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var token = Principal(("adminkit:via", "mcp"), ("adminkit:tid", "t-1"));
        var forged = Principal(("adminkit:via", "mcp"));
        await host.InUnitAsync(async (_, ct) =>
        {
            await LogAsync(host, token, "tests.token", ct);
            await LogAsync(host, forged, "tests.forged", ct);
            return 0;
        });

        await using var context = await host.ContextAsync();
        Assert.Equal("mcp", await context.AuditEntries.Where(e => e.Action == "tests.token").Select(e => e.Via).SingleAsync());
        Assert.Null(await context.AuditEntries.Where(e => e.Action == "tests.forged").Select(e => e.Via).SingleAsync());
    }

    private static System.Security.Claims.ClaimsPrincipal Principal(params (string Type, string Value)[] extra) =>
        new(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new(System.Security.Claims.ClaimTypes.Name, "Ada"), .. extra.Select(c => new System.Security.Claims.Claim(c.Type, c.Value))],
            AdminKitAuthentication.Scheme));

    private static async Task LogAsync(DatabaseHost host, System.Security.Claims.ClaimsPrincipal user, string action, CancellationToken ct)
    {
        var state = new AdminAuthenticationState();
        state.Set(user);
        var inner = new AdminContext(state);
        var log = new AdminAuditLog(new DecoratedContext(inner), inner, host.Get<AdminAuditWriter>(), host.Get<AdminUnitOfWork>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<AdminAuditLog>.Instance);
        await log.WriteAsync(new AdminAuditEntry(action, "test", TargetId: null), ct);
    }

    private sealed class DecoratedContext(IAdminContext inner) : IAdminContext
    {
        public AdminActor Actor => inner.Actor;

        public System.Net.IPAddress? RemoteIp => inner.RemoteIp;

        public string CorrelationId => inner.CorrelationId;

        public bool IsMfaSession => inner.IsMfaSession;
    }

    private static Task<long> WriteAsync(DatabaseHost host, string action, IPAddress? ip, CancellationToken cancellationToken) =>
        host.Get<AdminAuditWriter>().WriteAsync(Actor, new AdminAuditEntry(action, "test", TargetId: null), ip, "correlation", cancellationToken);
}
