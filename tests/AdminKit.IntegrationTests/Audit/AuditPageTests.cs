using System.Net;
using AdminKit.Audit;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.Roles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AdminKit.IntegrationTests.Audit;

/// <summary>The reader of the audit page and the page itself on a real database.</summary>
public sealed class AuditPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Seed = """
        INSERT INTO admin.audit_entries (actor_kind, actor_id, actor_name, action, module, target_type, outcome, correlation_id)
        SELECT 'system', 'system:test', 'system:test', 'tests.seed', 'tests', 'test', 'succeeded', 'c' FROM generate_series(1, @p0)
        """;

    private static readonly AdminAuditFilter Tests = new() { Module = "tests" };

    [Fact]
    public async Task Keyset_paging_visits_every_entry_once_in_time_order_also_across_equal_times()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        await Sql.ExecAsync(host.Db, Seed, 7);         // one statement: seven rows with the same now()
        await Sql.ExecAsync(host.Db, Seed, 1);
        await Sql.ExecAsync(host.Db, Seed, 1);
        await InsertAsync(host.Db, "now() - interval '1 hour'", "succeeded", module: "tests"); // highest ID, oldest time
        await Sql.ExecAsync(host.Db, Seed, 1);
        var expected = await IdsAsync(host.Db, "WHERE module = 'tests' ORDER BY occurred_at DESC, id DESC");
        Assert.Equal(11, expected.Count);
        using var scope = host.As(await AdminWithAuditReadAsync(host.Db));

        var pages = new List<AdminAuditPage>();
        AdminAuditCursor? cursor = null;
        do
        {
            var page = await scope.AuditReader.ListAsync(new AdminAuditPageRequest(Tests, 3, cursor));
            pages.Add(page);
            cursor = page.Older;
        }
        while (cursor is not null);

        Assert.Equal(expected, pages.SelectMany(p => p.Items).Select(i => i.Id));
        Assert.Equal([3, 3, 3, 2], pages.Select(p => p.Items.Count));
        Assert.Null(pages[0].Newer);
        Assert.All(pages.Skip(1), p => Assert.NotNull(p.Newer));
        Assert.Equal(expected[^1], pages[^1].Items[^1].Id);

        // Back from the last page with "Newer": the same pages in reverse, and no newer link on the first.
        var back = new List<AdminAuditPage>();
        cursor = pages[^1].Newer;
        while (cursor is not null)
        {
            var page = await scope.AuditReader.ListAsync(new AdminAuditPageRequest(Tests, 3, cursor, AdminAuditDirection.Newer));
            back.Add(page);
            cursor = page.Newer;
        }

        Assert.Equal(pages.Take(3).Reverse().Select(p => p.Items.Select(i => i.Id)), back.Select(p => p.Items.Select(i => i.Id)));
        Assert.Null(back[^1].Newer);
        Assert.All(back, p => Assert.NotNull(p.Older));
    }

    [Fact]
    public async Task The_reader_needs_audit_read_with_an_mfa_session_and_the_built_in_Admin_has_it_but_not_Manager()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var admin = Guid.NewGuid();
        var manager = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, admin, AdminBuiltInRoleIds.Admin);
        await RoleRows.AssignAsync(host.Db, manager, AdminBuiltInRoleIds.Manager);
        var request = new AdminAuditPageRequest(new AdminAuditFilter(), 25);

        using (var scope = host.As(admin))
        {
            await scope.AuditReader.ListAsync(request);
        }

        using (var scope = host.As(admin, mfa: false))
        {
            Assert.Equal(AdminForbiddenReason.MfaRequired, (await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.AuditReader.ListAsync(request))).Reason);
            Assert.Equal(AdminForbiddenReason.MfaRequired, (await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.AuditReader.GetAsync(1))).Reason);
        }

        using (var scope = host.As(manager))
        {
            Assert.Equal(AdminForbiddenReason.MissingPermission, (await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.AuditReader.ListAsync(request))).Reason);
            Assert.Equal(AdminForbiddenReason.MissingPermission, (await Assert.ThrowsAsync<AdminForbiddenException>(() => scope.AuditReader.GetAsync(1))).Reason);
        }
    }

    [Fact]
    public async Task Reading_writes_no_audit_entry()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var id = await InsertAsync(host.Db, "now()", "succeeded");
        using var scope = host.As(await AdminWithAuditReadAsync(host.Db));
        var before = await host.CountAsync("SELECT count(*) FROM admin.audit_entries");

        await scope.AuditReader.ListAsync(new AdminAuditPageRequest(new AdminAuditFilter(), 25));
        await scope.AuditReader.GetAsync(id);

        Assert.Equal(before, await host.CountAsync("SELECT count(*) FROM admin.audit_entries"));
    }

    [Fact]
    public async Task An_attempt_without_a_result_is_pending_then_unknown_and_the_outcome_filter_finds_it()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var unknown = await InsertAsync(host.Db, "now() - interval '10 minutes'", "attempted");
        var pending = await InsertAsync(host.Db, "now()", "attempted");
        var paired = await InsertAsync(host.Db, "now() - interval '10 minutes'", "attempted");
        var result = await InsertAsync(host.Db, "now()", "failed", attemptId: paired);
        var succeeded = await InsertAsync(host.Db, "now()", "succeeded");
        using var scope = host.As(await AdminWithAuditReadAsync(host.Db));

        var all = await ListAsync(scope, new AdminAuditFilter { Module = "orders" });

        Assert.Equal(
            new Dictionary<long, string> { [unknown] = "unknown", [pending] = "pending", [paired] = "attempted", [result] = "failed", [succeeded] = "succeeded" },
            all.ToDictionary(i => i.Id, i => i.State));
        Assert.Equal([unknown], (await ListAsync(scope, new AdminAuditFilter { Outcome = "unknown" })).Select(i => i.Id));
        Assert.Equal(new[] { unknown, pending, paired }.Order(), (await ListAsync(scope, new AdminAuditFilter { Outcome = "attempted" })).Select(i => i.Id).Order());
        Assert.Equal([result], (await ListAsync(scope, new AdminAuditFilter { Outcome = "failed" })).Select(i => i.Id));

        var attempt = await scope.AuditReader.GetAsync(paired);
        var outcome = await scope.AuditReader.GetAsync(result);
        var lost = await scope.AuditReader.GetAsync(unknown);
        Assert.Equal((result, (long?)null, "attempted"), (attempt!.ResultId, attempt.AttemptId, attempt.Entry.State));
        Assert.Equal(((long?)null, (long?)paired), (outcome!.ResultId, outcome.AttemptId));
        Assert.Equal("unknown", lost!.Entry.State);
        Assert.Null(await scope.AuditReader.GetAsync(long.MaxValue));
    }

    [Fact]
    public async Task The_filters_are_exact_and_combine()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var a = await InsertAsync(host.Db, "now() - interval '2 days'", "succeeded", ip: "203.0.113.7", actorId: "a-1", targetId: "1", correlation: "c-1");
        var b = await InsertAsync(host.Db, "now() - interval '1 day'", "succeeded", ip: "203.0.113.200", actorId: "a-2", targetId: "2", action: "orders.cancel");
        var c = await InsertAsync(host.Db, "now()", "failed", ip: "198.51.100.1", actorId: "a-1", targetId: "1");
        var cli = await InsertAsync(host.Db, "now()", "succeeded", actorKind: "system", actorId: "system:cli", targetId: null);
        using var scope = host.As(await AdminWithAuditReadAsync(host.Db));
        var now = DateTimeOffset.UtcNow;

        async Task<long[]> Ids(AdminAuditFilter filter) => [.. (await ListAsync(scope, filter)).Select(i => i.Id).Order()];

        Assert.Equal([a, c], await Ids(new AdminAuditFilter { ActorId = "a-1" }));
        Assert.Equal([cli], await Ids(new AdminAuditFilter { ActorKind = "system" }));
        Assert.Equal([a, c], await Ids(new AdminAuditFilter { TargetType = "order", TargetId = "1" }));
        Assert.Equal([b], await Ids(new AdminAuditFilter { Action = "orders.cancel" }));
        Assert.Equal([a], await Ids(new AdminAuditFilter { CorrelationId = "c-1" }));
        Assert.Equal([a], await Ids(new AdminAuditFilter { Ip = AdminAuditIpFilter.Parse("203.0.113.7") }));
        Assert.Equal([a, b], await Ids(new AdminAuditFilter { Ip = AdminAuditIpFilter.Parse("203.0.113.0/24") }));
        Assert.Equal([b, c, cli], await Ids(new AdminAuditFilter { From = now.AddHours(-36) }));
        Assert.Equal([a, b], await Ids(new AdminAuditFilter { To = now.AddHours(-12) }));
        Assert.Empty(await Ids(new AdminAuditFilter { To = DateTimeOffset.Parse("2000-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture) }));
        Assert.Equal([b], await Ids(new AdminAuditFilter { From = now.AddHours(-36), To = now.AddHours(-12) }));
        Assert.Equal([c], await Ids(new AdminAuditFilter { ActorId = "a-1", Outcome = "failed" }));
        Assert.Empty(await Ids(new AdminAuditFilter { ActorId = "a-" }));
    }

    [Fact]
    public async Task An_IPv4_filter_also_finds_rows_stored_in_the_IPv4_mapped_IPv6_form()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        var plain = await InsertAsync(host.Db, "now()", "succeeded", ip: "203.0.113.7");
        var mapped = await InsertAsync(host.Db, "now()", "succeeded", ip: "::ffff:203.0.113.7");
        var mappedNeighbour = await InsertAsync(host.Db, "now()", "succeeded", ip: "::ffff:203.0.113.200");
        await InsertAsync(host.Db, "now()", "succeeded", ip: "::ffff:198.51.100.1");
        await InsertAsync(host.Db, "now()", "succeeded", ip: "2001:db8::7");
        using var scope = host.As(await AdminWithAuditReadAsync(host.Db));

        async Task<long[]> Ids(string ip) => [.. (await ListAsync(scope, new AdminAuditFilter { Ip = AdminAuditIpFilter.Parse(ip) })).Select(i => i.Id).Order()];

        Assert.Equal([plain, mapped], await Ids("203.0.113.7"));
        Assert.Equal([plain, mapped], await Ids("::ffff:203.0.113.7"));
        Assert.Equal([plain, mapped, mappedNeighbour], await Ids("203.0.113.0/24"));
        Assert.Equal([plain, mapped, mappedNeighbour], await Ids("::ffff:203.0.113.0/120"));
    }

    [Fact]
    public async Task The_writer_stores_an_IPv4_mapped_client_address_as_IPv4()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        using var host = AdminKitHosts.Build(o => o.UseNpgsql(db));
        var writer = host.Services.GetRequiredService<AdminAuditWriter>();

        await host.Services.GetRequiredService<IAdminUnitOfWork>().ExecuteAsync(async ct => await writer.WriteAsync(
            AdminActor.System("test"), new AdminAuditEntry("orders.refund", "order", "1"), IPAddress.Parse("::ffff:203.0.113.7"), "c", ct));

        Assert.Equal("203.0.113.7", await Sql.ScalarAsync(db, "SELECT host(ip) FROM admin.audit_entries WHERE action = 'orders.refund'"));
    }

    [Fact]
    public async Task A_time_range_page_is_an_index_range_scan_on_occurred_at_and_id()
    {
        using var host = await RoleHost.CreateAsync(postgres, recordAudit: false);
        await Sql.ExecAsync(host.Db, Seed, 50);
        await using var context = await host.Host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        var now = DateTimeOffset.UtcNow;
        var request = new AdminAuditPageRequest(
            new AdminAuditFilter { From = now.AddDays(-1), To = now.AddDays(1) }, 50, new AdminAuditCursor(now, long.MaxValue));

        await using var command = AdminAuditReader.PageQuery(context, request, now).Take(51).CreateDbCommand();
        await using var connection = new NpgsqlConnection(host.Db);
        await connection.OpenAsync();
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off; SET enable_bitmapscan = off", connection))
        {
            await off.ExecuteNonQueryAsync();
        }

        command.Connection = connection;
        command.CommandText = "EXPLAIN " + command.CommandText;
        var plan = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                plan.Add(reader.GetString(0));
            }
        }

        var text = string.Join('\n', plan);
        Assert.Contains("Index Scan Backward using ix_audit_entries_occurred_at_id", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Sort", plan[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_shows_the_redacted_entry_as_text_and_no_secret()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true);
        using (var scope = host.Services.CreateScope())
        {
            var log = scope.ServiceProvider.GetRequiredService<IAdminAuditLog>();
            await scope.ServiceProvider.GetRequiredService<IAdminUnitOfWork>().ExecuteAsync(async ct =>
            {
                await log.WriteAsync(
                new AdminAuditEntry(
                    "orders.refund",
                    "order",
                    "42",
                    new { Password = "hunter2-pass", Name = "<script>alert(1)</script>" },
                    new { ApiKey = "sk-live-0123", Name = "Refunded", Secret = new byte[] { 1, 2 } },
                    "customer <b>request</b>"),
                ct);
                return 0;
            });
        }

        var id = (long)(await Sql.ScalarAsync(db, "SELECT id FROM admin.audit_entries WHERE action = 'orders.refund'"))!;
        using var client = host.Client();
        var cookie = host.AdminCookie(await AdminWithAuditReadAsync(db), mfa: true);

        using var response = await client.GetAsync($"/admin/audit?action=orders.refund&entry={id}", cookie);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("adminkit-audit-row", html, StringComparison.Ordinal);
        Assert.Contains("adminkit-audit-detail", html, StringComparison.Ordinal);
        Assert.Contains("&quot;Password&quot;: &quot;***&quot;", html, StringComparison.Ordinal);
        Assert.Contains("&quot;ApiKey&quot;: &quot;***&quot;", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("customer &lt;b&gt;request&lt;/b&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2-pass", html, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-0123", html, StringComparison.Ordinal);
    }

    private static async Task<Guid> AdminWithAuditReadAsync(string db)
    {
        var admin = Guid.NewGuid();
        await RoleRows.AssignAsync(db, admin, AdminBuiltInRoleIds.Admin);
        return admin;
    }

    private static async Task<IReadOnlyList<AdminAuditListItem>> ListAsync(AdminScope scope, AdminAuditFilter filter) =>
        (await scope.AuditReader.ListAsync(new AdminAuditPageRequest(filter, 100))).Items;

    /// <summary>Inserts one entry as the superuser with the triggers off, so <paramref name="time"/> is kept.</summary>
    private static async Task<long> InsertAsync(
        string db, string time, string outcome, long? attemptId = null, string module = "orders", string? ip = null,
        string actorKind = "admin", string actorId = "a-1", string? targetId = "1", string action = "orders.refund", string correlation = "c")
    {
        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"""
            SET session_replication_role = replica;
            INSERT INTO admin.audit_entries (occurred_at, actor_kind, actor_id, actor_name, ip, action, module, target_type, target_id, outcome, attempt_id, correlation_id)
            VALUES ({time}, @kind, @actor, @actor, @ip::inet, @action, @module, 'order', @target, @outcome, @attempt, @correlation)
            RETURNING id;
            """,
            connection);
        command.Parameters.AddWithValue("kind", actorKind);
        command.Parameters.AddWithValue("actor", actorId);
        command.Parameters.AddWithValue("ip", (object?)ip ?? DBNull.Value).NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text;
        command.Parameters.AddWithValue("action", module == "orders" ? action : module + ".seed");
        command.Parameters.AddWithValue("module", module);
        command.Parameters.AddWithValue("target", (object?)targetId ?? DBNull.Value);
        command.Parameters.AddWithValue("outcome", outcome);
        command.Parameters.AddWithValue("attempt", (object?)attemptId ?? DBNull.Value).NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bigint;
        command.Parameters.AddWithValue("correlation", correlation);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<IReadOnlyList<long>> IdsAsync(string db, string where)
    {
        var text = (string)(await Sql.ScalarAsync(db, $"SELECT string_agg(id::text, ',') FROM (SELECT id FROM admin.audit_entries {where}) t"))!;
        return [.. text.Split(',').Select(long.Parse)];
    }
}
