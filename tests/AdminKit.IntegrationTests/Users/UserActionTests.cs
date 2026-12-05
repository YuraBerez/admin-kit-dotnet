using System.Globalization;
using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Modules;
using AdminKit.Security;
using AdminKit.TestModule;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Users;

/// <summary>
/// The built-in user actions (block, unblock, reset password) with the real runner, authorization,
/// unit of work and audit log on PostgreSQL, and the action bars in the prerender of the user pages.
/// </summary>
public sealed class UserActionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, a.target_id, a.reason, r.outcome, r.reason, r.after::text), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'users.%'
        """;

    private static readonly string[] Actions = ["users.customer.read", "users.customer.block", "users.customer.reset_password"];

    [Fact]
    public async Task A_block_an_unblock_and_a_password_reset_write_attempted_then_succeeded_with_the_shapes()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var admin = await RoleRows.AdminWithAsync(db, Actions);
        await using var scope = Circuit(host, admin);
        var runner = scope.ServiceProvider.GetRequiredService<AdminActionRunner>();

        Assert.Equal(AdminActionStatus.Succeeded, (await runner.RunAsync("users.customer.block", new("customer", "c-1"), "ticket 1")).Status);
        Assert.Equal(AdminActionStatus.Succeeded, (await runner.RunAsync("users.customer.unblock", new("customer", "c/2+x"), "ticket 2")).Status);
        Assert.Equal(AdminActionStatus.Succeeded, (await runner.RunAsync("users.customer.reset_password", new("customer", "c-1"), "ticket 3")).Status);

        Assert.Equal(
            """users.customer.block|c-1|ticket 1|succeeded|ticket 1|{"blocked": true},users.customer.unblock|c/2+x|ticket 2|succeeded|ticket 2|{"blocked": false},users.customer.reset_password|c-1|ticket 3|succeeded|ticket 3""",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(admin.ToString(), await Sql.ScalarAsync(db, "SELECT DISTINCT actor_id FROM admin.audit_entries WHERE action LIKE 'users.%'"));
        Assert.Equal(3, host.Services.GetRequiredService<FakeUserData>().Writes);
    }

    [Fact]
    public async Task A_bulk_block_of_three_users_with_one_failure_gives_two_succeeded_and_one_failed()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var data = host.Services.GetRequiredService<FakeUserData>();
        data.Users.Add(new FakeUser("customer", "c-3", "Cy Customer"));
        data.ResultFor["c/2+x"] = AdminUserResult.Conflict("bob@example.com is already blocked");
        var admin = await RoleRows.AdminWithAsync(db, Actions);
        await using var scope = Circuit(host, admin);

        var bulk = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunBulkAsync(
            "users.customer.block", [new("customer", "c-1"), new("customer", "c/2+x"), new("customer", "c-3")], "spam wave");

        Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Failed, AdminActionStatus.Succeeded], bulk.Runs.Select(r => r.Status));
        Assert.Equal(
            """users.customer.block|c-1|spam wave|succeeded|spam wave|{"blocked": true},users.customer.block|c/2+x|spam wave|failed|conflict,users.customer.block|c-3|spam wave|succeeded|spam wave|{"blocked": true}""",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.audit_entries WHERE coalesce(reason, '') || coalesce(after::text, '') LIKE '%@%'"));
    }

    [Fact]
    public async Task A_bulk_block_of_101_users_is_refused_and_writes_nothing()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var admin = await RoleRows.AdminWithAsync(db, Actions);
        await using var scope = Circuit(host, admin);
        var targets = Enumerable.Range(0, 101).Select(i => new AdminUserRef("customer", "c-" + i.ToString(CultureInfo.InvariantCulture))).ToList();

        var bulk = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunBulkAsync("users.customer.block", targets, "spam wave");

        Assert.Equal(AdminActionRefusal.BulkLimit, bulk.Refusal);
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
        Assert.Empty(host.Services.GetRequiredService<FakeUserData>().Calls);
    }

    [Fact]
    public async Task A_block_of_a_partner_id_through_the_customer_type_is_not_found_and_changes_nothing()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var admin = await RoleRows.AdminWithAsync(db, Actions);
        await using var scope = Circuit(host, admin);

        var run = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("users.customer.block", new("customer", "p-1"), "ticket");

        Assert.Equal(AdminActionStatus.Failed, run.Status);
        Assert.Equal(0, host.Services.GetRequiredService<FakeUserData>().Writes);
        Assert.Equal("users.customer.block|p-1|ticket|failed|not_found", await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task A_block_without_an_mfa_session_is_denied_and_writes_nothing()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db, AdminMfaPolicy.SensitivePermissionsOnly);
        var admin = await RoleRows.AdminWithAsync(db, Actions);
        await using var scope = Circuit(host, admin, mfa: false);

        var run = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("users.customer.block", new("customer", "c-1"), "ticket");

        Assert.Equal((AdminActionStatus.Forbidden, AdminForbiddenReason.MfaRequired), (run.Status, run.Forbidden));
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(0, host.Services.GetRequiredService<FakeUserData>().Writes);
    }

    [Fact]
    public async Task The_prerender_shows_the_action_bars_only_for_the_permissions_of_the_type()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var holder = await RoleRows.AdminWithAsync(db, [.. Actions, "users.partner.read"]);
        var reader = await RoleRows.AdminWithAsync(db, "users.customer.read");

        var list = await GetAsync(client, "/admin/users/customer", host.AdminCookie(holder, mfa: true));
        var detail = await GetAsync(client, "/admin/users/customer/details?id=c-1", host.AdminCookie(holder, mfa: true));
        var partner = await GetAsync(client, "/admin/users/partner", host.AdminCookie(holder, mfa: true));
        var readOnly = await GetAsync(client, "/admin/users/customer/details?id=c-1", host.AdminCookie(reader, mfa: true));

        Assert.Contains("adminkit-users-bulk", list, StringComparison.Ordinal);
        Assert.Contains("data-adminkit-action=\"users.customer.reset_password\"", list, StringComparison.Ordinal);
        Assert.Contains("data-adminkit-action=\"users.customer.block\"", detail, StringComparison.Ordinal);
        Assert.Contains("data-adminkit-action=\"users.customer.unblock\"", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("data-adminkit-action", partner, StringComparison.Ordinal);
        Assert.DoesNotContain("data-adminkit-action", readOnly, StringComparison.Ordinal);
    }

    private static TestHostFactory Host(string db, AdminMfaPolicy? mfa = null) =>
        PipelineHost.Create("plain", connectionString: db, testModule: true, mfa: mfa, extra: DenyMatrixTests.UserStores);

    /// <summary>A DI scope with a signed-in admin, as a circuit.</summary>
    private static AsyncServiceScope Circuit(TestHostFactory host, Guid adminId, bool mfa = true)
    {
        var scope = host.Services.CreateAsyncScope();
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, adminId.ToString())];
        if (mfa)
        {
            claims.Add(new Claim(AdminSessionClaims.AuthenticationMethod, AdminSessionClaims.Mfa));
        }

        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return scope;
    }

    private static async Task<string> GetAsync(HttpClient client, string url, string cookie)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {response.Headers.Location}");
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
