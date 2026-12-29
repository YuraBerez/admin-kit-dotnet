using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Modules;
using AdminKit.Security;
using AdminKit.TestHost;
using AdminKit.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Users;

/// <summary>
/// The user pages and actions over the AdminKit.Identity store (scenario <c>identity-users</c>):
/// the cross-type row of the users module with a real Identity table, and a host callback that
/// throws with a token (docs/plans/identity.md, section 11, host level).
/// </summary>
public sealed class IdentityUserTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, a.target_id, r.outcome, r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'users.%'
        """;

    private static readonly string[] Customer =
        ["users.customer.read", "users.customer.edit", "users.customer.change_email", "users.customer.block", "users.customer.reset_password"];

    [Fact]
    public async Task A_partner_id_through_the_customer_type_is_not_found_and_a_block_of_it_changes_nothing()
    {
        var db = await SeededDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, Customer);
        var before = await StampAsync(db, "p1");

        var html = await GetAsync(client, "/admin/users/customer/details?id=p1", host.AdminCookie(admin, mfa: true));
        var own = await GetAsync(client, "/admin/users/customer/details?id=c1", host.AdminCookie(admin, mfa: true));
        await using var scope = Circuit(host, admin);
        var run = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("users.customer.block", new("customer", "p1"), "ticket");

        Assert.Contains("adminkit-user-not-found", html, StringComparison.Ordinal);
        Assert.DoesNotContain("pat@example.com", html, StringComparison.Ordinal);
        Assert.Contains("ada@example.com", own, StringComparison.Ordinal);
        Assert.Equal(AdminActionStatus.Failed, run.Status);
        Assert.Equal("users.customer.block|p1|failed|not_found", await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(before, await StampAsync(db, "p1"));
    }

    [Fact]
    public async Task A_block_through_the_identity_store_is_saved_and_audited()
    {
        var db = await SeededDatabaseAsync();
        await using var host = Host(db);
        var admin = await RoleRows.AdminWithAsync(db, Customer);
        var before = await StampAsync(db, "c1");
        await using var scope = Circuit(host, admin);

        var run = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("users.customer.block", new("customer", "c1"), "ticket");

        Assert.Equal(AdminActionStatus.Succeeded, run.Status);
        Assert.Equal("users.customer.block|c1|succeeded|ticket", await Sql.ScalarAsync(db, Pairs));
        Assert.NotEqual(before, await StampAsync(db, "c1"));
        Assert.Equal("infinity", await Sql.ScalarAsync(db, "SELECT \"LockoutEnd\"::text FROM app.\"AspNetUsers\" WHERE \"Id\" = 'c1'"));
    }

    [Fact]
    public async Task A_callback_that_throws_with_a_token_gives_a_log_and_an_audit_row_without_the_token()
    {
        var db = await SeededDatabaseAsync();
        await using var host = Host(db);
        var admin = await RoleRows.AdminWithAsync(db, Customer);
        await using var scope = Circuit(host, admin);
        var users = scope.ServiceProvider.GetRequiredService<IAdminUserService>();
        var customer = scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>().Find("customer")!;

        var reset = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("users.customer.reset_password", new("customer", "c1"), "ticket 1");
        var ada = (await users.FindAsync(customer, "c1"))!;
        await Assert.ThrowsAsync<AdminUserStoreException>(() => users.RequestEmailChangeAsync(customer, ada, "ada.new@example.com", "ticket 2"));

        Assert.Equal(AdminActionStatus.Failed, reset.Status);
        var tokens = host.Services.GetRequiredService<HostIdentityTokens>().Tokens.ToList();
        Assert.Equal(2, tokens.Count);
        Assert.Contains(host.Log.Exceptions, e => e.Contains(nameof(AdminIdentityCallbackException), StringComparison.Ordinal) && e.Contains("SendPasswordReset", StringComparison.Ordinal));
        Assert.Contains(host.Log.Exceptions, e => e.Contains("SendEmailChangeConfirmation", StringComparison.Ordinal));
        var audit = (string)(await Sql.ScalarAsync(db, """
            SELECT string_agg(concat_ws('|', action, outcome, reason, before::text, after::text), ',') FROM admin.audit_entries
            """))!;
        Assert.Contains("users.customer.reset_password", audit, StringComparison.Ordinal);
        Assert.Contains("users.customer.change_email", audit, StringComparison.Ordinal);
        var logs = string.Join('\n', host.Log.Entries.Select(e => e.Message).Concat(host.Log.Exceptions));
        foreach (var token in tokens)
        {
            foreach (var text in new[] { token, Uri.EscapeDataString(token) })
            {
                Assert.DoesNotContain(text, logs, StringComparison.Ordinal);
                Assert.DoesNotContain(text, audit, StringComparison.Ordinal);
            }
        }
    }

    private static TestHostFactory Host(string db) =>
        PipelineHost.Create("identity-users", connectionString: db, mfa: AdminMfaPolicy.SensitivePermissionsOnly);

    private static async Task<object?> StampAsync(string db, string id) =>
        await Sql.ScalarAsync(db, $"SELECT \"SecurityStamp\" FROM app.\"AspNetUsers\" WHERE \"Id\" = '{id}'"); // The IDs are constants of the test.

    /// <summary>A migrated database with the Identity tables and three users.</summary>
    private async Task<string> SeededDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        await using var context = new HostIdentityDbContext(new DbContextOptionsBuilder<HostIdentityDbContext>().UseNpgsql(db).Options);
        await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        context.Users.AddRange(
            User("c1", "ada", "ada@example.com", "customer"),
            User("c2", "bob", "bob@example.com", "customer"),
            User("p1", "pat", "pat@example.com", "partner"));
        await context.SaveChangesAsync();
        return db;
    }

    private static HostUser User(string id, string name, string email, string kind) => new()
    {
        Id = id,
        UserName = name,
        NormalizedUserName = name.ToUpperInvariant(),
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        EmailConfirmed = true,
        Kind = kind,
        SecurityStamp = Guid.NewGuid().ToString(),
        ConcurrencyStamp = Guid.NewGuid().ToString(),
        LockoutEnabled = true,
    };

    /// <summary>A DI scope with a signed-in admin with an MFA session, as a circuit.</summary>
    private static AsyncServiceScope Circuit(TestHostFactory host, Guid adminId)
    {
        var scope = host.Services.CreateAsyncScope();
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, adminId.ToString()), new(AdminSessionClaims.AuthenticationMethod, AdminSessionClaims.Mfa)];
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return scope;
    }

    private static async Task<string> GetAsync(HttpClient client, string url, string cookie)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {response.Headers.Location}");
        return await response.Content.ReadAsStringAsync();
    }
}
