using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using AdminKit.StoreBilling;
using AdminKit.TestHost;
using AdminKit.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using StoreBilling.Entitlements;

namespace AdminKit.IntegrationTests.Billing;

/// <summary>
/// The subscriptions tab: grants and revokes on the StoreBilling EF Core store with the real
/// authorization, unit of work and audit log on PostgreSQL (docs/plans/subscriptions.md, PR 3).
/// </summary>
public sealed class BillingSubscriptionsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, a.target_type, a.target_id, a.reason, r.outcome, r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'billing.grants.%'
        """;

    private static readonly AdminUserRef Ada = new("customer", "c-1");

    [Fact]
    public async Task A_grant_then_a_revoke_change_the_access_and_are_audited_on_the_user()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = await EfHostAsync(db);
        var admin = await RoleRows.AdminWithAsync(db, "billing.read", "billing.grant");
        await using var circuit = Circuit(host, admin);
        var service = circuit.ServiceProvider.GetRequiredService<BillingService>();

        var granted = await service.GrantAsync(Ada, "premium", null, null, "ticket 11", default);

        Assert.Equal(GrantWriteStatus.Done, granted.Status);
        Assert.Equal($"admin:{admin}", granted.Grant!.GrantedBy);
        Assert.Equal("premium", Assert.Single((await service.GetAccessAsync(Ada, default))!.Entitlements).Key);

        var revoked = await service.RevokeAsync(Ada, granted.Grant.Id, "ticket 12", default);

        Assert.Equal(GrantWriteStatus.Done, revoked.Status);
        Assert.Empty((await service.GetAccessAsync(Ada, default))!.Entitlements);
        var row = Assert.Single((await service.ListManualGrantsAsync(Ada, 0, default))!.Items);
        Assert.Equal(ManualGrantState.Revoked, row.State);
        Assert.Equal(
            "billing.grants.create|customer|c-1|ticket 11|succeeded|ticket 11,billing.grants.revoke|customer|c-1|ticket 12|succeeded|ticket 12",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            $"{granted.Grant.Id}|premium|t|t",
            await Sql.ScalarAsync(db, "SELECT concat_ws('|', after->>'grantId', after->>'entitlement', after ? 'startsAt', after->'endsAt' = 'null'::jsonb) FROM admin.audit_entries WHERE outcome = 'succeeded' AND action = 'billing.grants.create'"));
        Assert.Equal(
            """{"endsAt": null, "revoked": true, "entitlement": "premium"}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE outcome = 'succeeded' AND action = 'billing.grants.revoke'"));
    }

    [Fact]
    public async Task A_revoke_of_another_users_grant_is_audited_as_not_found_and_keeps_the_grant()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = await EfHostAsync(db);
        var admin = await RoleRows.AdminWithAsync(db, "billing.read", "billing.grant");
        await using var circuit = Circuit(host, admin);
        var service = circuit.ServiceProvider.GetRequiredService<BillingService>();
        var bob = new AdminUserRef("customer", "c-2");
        var grant = (await service.GrantAsync(bob, "premium", null, null, "ticket 1", default)).Grant!;

        var result = await service.RevokeAsync(Ada, grant.Id, "ticket 2", default);

        Assert.Equal(GrantWriteStatus.NotFound, result.Status);
        Assert.Equal(ManualGrantState.Active, Assert.Single((await service.ListManualGrantsAsync(bob, 0, default))!.Items).State);
        Assert.EndsWith("billing.grants.revoke|customer|c-1|ticket 2|failed|not_found", (string)(await Sql.ScalarAsync(db, Pairs))!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_grant_without_an_mfa_session_is_denied_and_writes_nothing()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = await EfHostAsync(db);
        var admin = await RoleRows.AdminWithAsync(db, "billing.read", "billing.grant");
        await using var circuit = Circuit(host, admin, mfa: false);
        var service = circuit.ServiceProvider.GetRequiredService<BillingService>();

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => service.GrantAsync(Ada, "premium", null, null, "ticket", default));

        Assert.Equal("billing.grant", ex.Permission);
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
        Assert.Empty((await service.ListManualGrantsAsync(Ada, 0, default))!.Items);
    }

    [Fact]
    public async Task The_tab_shows_for_a_customer_and_not_for_a_partner()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = await EfHostAsync(db);
        using var client = host.Client();
        var manager = await RoleRows.AdminWithAsync(db, "users.customer.read", "users.partner.read", "billing.read");

        var customer = await GetAsync(client, "/admin/users/customer/details?id=c-1", host.AdminCookie(manager, mfa: true));
        var partner = await GetAsync(client, "/admin/users/partner/details?id=p-1", host.AdminCookie(manager, mfa: true));

        Assert.Contains("Subscriptions", customer, StringComparison.Ordinal);
        Assert.Contains("adminkit-billing-tab", customer, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-billing-grant-open", customer, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-billing-tab", partner, StringComparison.Ordinal);
        Assert.DoesNotContain("Subscriptions", partner, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mapped_user_type_that_is_not_registered_stops_the_start()
    {
        using var host = AdminKitHosts.Build(o => o.UseNpgsql("Host=localhost;Database=unused"), modules: b => b.AddStoreBilling(s => s.MapUserType("customer")));

        var errors = host.Services.GetRequiredService<AdminUserTypeCatalog>().Errors;

        Assert.Contains(errors, e => e.Contains("has the user type 'customer', which is not registered", StringComparison.Ordinal));
    }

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

    /// <summary>The host with the user stores and the EF Core store; the tables of <see cref="TestBillingDbContext"/> are created here.</summary>
    private static async Task<TestHostFactory> EfHostAsync(string db)
    {
        var host = PipelineHost.Create("plain", connectionString: db, extra: new Dictionary<string, string?> { ["AdminKit:Billing"] = "ef", ["AdminKit:UserStores"] = "true" });
        host.CreateClient().Dispose();
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestBillingDbContext>().GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        return host;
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
