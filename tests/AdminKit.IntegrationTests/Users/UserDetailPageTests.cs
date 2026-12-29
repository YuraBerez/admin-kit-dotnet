using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using AdminKit.TestModule;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.IntegrationTests.Users;

/// <summary>
/// The user detail page in prerender and the two writes of PR 2 (profile edit, email change) with
/// the real authorization, unit of work and audit log on PostgreSQL.
/// </summary>
public sealed class UserDetailPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, a.target_type, a.target_id, a.reason, r.outcome, r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'users.%'
        """;

    private static readonly string[] AllCustomer = ["users.customer.read", "users.customer.edit", "users.customer.change_email", TestModulePermissions.Read];

    [Fact]
    public async Task The_prerender_shows_the_user_and_its_tab_for_an_id_that_needs_encoding()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "users.customer.read", TestModulePermissions.Read);

        var ada = await GetAsync(client, "/admin/users/customer/details?id=c-1", host.AdminCookie(admin, mfa: true));
        var bob = await GetAsync(client, "/admin/users/customer/details?id=c%2F2%2Bx", host.AdminCookie(admin, mfa: true));

        Assert.Contains("Ada Customer", ada, StringComparison.Ordinal);
        Assert.Contains("Pending: ada.new@example.com", ada, StringComparison.Ordinal);
        Assert.Contains("module-user-tab", ada, StringComparison.Ordinal);
        Assert.Contains("customer/c-1", ada, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-user-edit", ada, StringComparison.Ordinal);
        Assert.Contains("Bob Customer", bob, StringComparison.Ordinal);
        Assert.Contains("customer/c/2+x", WebUtility.HtmlDecode(bob), StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"javascript:", bob, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_holder_of_every_customer_permission_gets_not_found_and_no_tab_for_a_partner_id_and_cannot_change_it()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var data = host.Services.GetRequiredService<FakeUserData>();
        var admin = await RoleRows.AdminWithAsync(db, AllCustomer);

        var html = await GetAsync(client, "/admin/users/customer/details?id=p-1", host.AdminCookie(admin, mfa: true));

        Assert.Contains("adminkit-user-not-found", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Pat Partner", html, StringComparison.Ordinal);
        Assert.DoesNotContain("module-user-tab", html, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-user-change-email", html, StringComparison.Ordinal);

        await using var scope = Circuit(host, admin);
        var users = scope.ServiceProvider.GetRequiredService<IAdminUserService>();
        var customer = scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>().Find("customer")!;
        var partner = new AdminUserDetails { Id = "p-1", DisplayName = "Pat Partner", Email = "pat@example.com" };

        var result = await users.RequestEmailChangeAsync(customer, partner, "pat.new@example.com", "ticket 1");

        Assert.Equal(AdminUserError.NotFound, result.Error);
        Assert.Equal(0, data.Writes);
        Assert.Equal("users.customer.change_email|customer|p-1|ticket 1|failed|not_found", await Sql.ScalarAsync(db, Pairs));
    }

    [Fact]
    public async Task A_profile_edit_and_an_email_change_write_attempted_and_succeeded_with_the_shapes_and_no_address()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        var admin = await RoleRows.AdminWithAsync(db, AllCustomer);
        await using var scope = Circuit(host, admin);
        var users = scope.ServiceProvider.GetRequiredService<IAdminUserService>();
        var customer = scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>().Find("customer")!;
        var ada = (await users.FindAsync(customer, "c-1"))!;

        var edit = await users.UpdateProfileAsync(customer, ada, new Dictionary<string, object?> { ["plan"] = "free", ["note"] = "private words" }, "ticket 2");
        var email = await users.RequestEmailChangeAsync(customer, ada, "ada.other@example.com", "ticket 3");

        Assert.True(edit.Succeeded);
        Assert.True(email.Succeeded);
        Assert.Equal(
            "users.customer.edit|customer|c-1|ticket 2|succeeded|ticket 2,users.customer.change_email|customer|c-1|ticket 3|succeeded|ticket 3",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"values": {"plan": "pro"}, "changed": ["plan", "note"]}""",
            await Sql.ScalarAsync(db, "SELECT before::text FROM admin.audit_entries WHERE action = 'users.customer.edit' AND outcome = 'succeeded'"));
        Assert.Equal(
            """{"values": {"plan": "free"}, "changed": ["plan", "note"]}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'users.customer.edit' AND outcome = 'succeeded'"));
        Assert.Equal(
            """{"oldAddressNotified": false, "pendingConfirmation": true}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE action = 'users.customer.change_email' AND outcome = 'succeeded'"));
        Assert.Equal(0L, await Sql.ScalarAsync(db, """
            SELECT count(*) FROM admin.audit_entries
            WHERE action LIKE 'users.%' AND (coalesce(before::text, '') || coalesce(after::text, '') || coalesce(reason, '')) ~ '(@|private words)'
            """));
        Assert.Equal(admin.ToString(), await Sql.ScalarAsync(db, "SELECT DISTINCT actor_id FROM admin.audit_entries WHERE action LIKE 'users.%'"));
    }

    [Fact]
    public async Task A_sensitive_write_without_mfa_is_denied_and_writes_nothing()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db, mfa: AdminMfaPolicy.SensitivePermissionsOnly);
        var admin = await RoleRows.AdminWithAsync(db, AllCustomer);
        await using var scope = Circuit(host, admin, mfa: false);
        var users = scope.ServiceProvider.GetRequiredService<IAdminUserService>();
        var customer = scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>().Find("customer")!;
        var ada = (await users.FindAsync(customer, "c-1"))!;

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => users.RequestEmailChangeAsync(customer, ada, "ada.other@example.com", "ticket"));

        Assert.Equal(AdminForbiddenReason.MfaRequired, ex.Reason);
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(0, host.Services.GetRequiredService<FakeUserData>().Writes);
    }

    [Fact]
    public async Task A_throwing_store_and_a_timed_out_store_write_failed_with_the_exception_type()
    {
        var db = await MigratedDatabaseAsync();

        // A fake clock: the store timeout fires only when the test moves the clock, so a slow
        // database write cannot trip it.
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = Host(db, timeoutSeconds: 1, services: s => s.AddSingleton<TimeProvider>(time));
        var data = host.Services.GetRequiredService<FakeUserData>();
        var admin = await RoleRows.AdminWithAsync(db, AllCustomer);
        await using var scope = Circuit(host, admin);
        var users = scope.ServiceProvider.GetRequiredService<IAdminUserService>();
        var customer = scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>().Find("customer")!;
        var ada = (await users.FindAsync(customer, "c-1"))!;
        var change = new Dictionary<string, object?> { ["score"] = 9L };

        data.Throw = new InvalidOperationException("store down");
        var failed = await Assert.ThrowsAsync<AdminUserStoreException>(() => users.UpdateProfileAsync(customer, ada, change, "first"));
        data.Throw = null;
        data.Gate = new TaskCompletionSource();
        var callsBefore = data.Calls.Count;
        var timedOutCall = users.UpdateProfileAsync(customer, ada, change, "second");

        // The store holds the call at the gate, so the timeout timer runs. Only then the clock moves.
        while (data.Calls.Count == callsBefore)
        {
            await Task.Yield();
        }

        time.Advance(TimeSpan.FromSeconds(2));
        var timedOut = await Assert.ThrowsAsync<AdminUserStoreException>(() => timedOutCall);
        data.Gate.SetResult();

        Assert.False(failed.TimedOut);
        Assert.True(timedOut.TimedOut);
        // The failed entry of the timed-out write is saved by WriteAroundAsync after the timeout surfaced: wait for it.
        Assert.Equal(
            "users.customer.edit|customer|c-1|first|failed|InvalidOperationException,users.customer.edit|customer|c-1|second|failed|TaskCanceledException",
            await PollAsync(db, Pairs, v => v.EndsWith("|failed|TaskCanceledException", StringComparison.Ordinal)));
    }

    /// <summary>Reads the scalar until <paramref name="done"/> is true or 10 seconds passed; returns the last value.</summary>
    private static async Task<string> PollAsync(string db, string sql, Func<string, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var value = (string)(await Sql.ScalarAsync(db, sql))!;
            if (done(value) || DateTime.UtcNow > until)
            {
                return value;
            }

            await Task.Delay(50);
        }
    }

    private static TestHostFactory Host(string db, AdminMfaPolicy? mfa = null, int? timeoutSeconds = null, Action<IServiceCollection>? services = null)
    {
        var extra = new Dictionary<string, string?>(DenyMatrixTests.UserStores);
        if (timeoutSeconds is { } seconds)
        {
            extra["AdminKit:UserStoreTimeoutSeconds"] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return PipelineHost.Create("plain", connectionString: db, testModule: true, mfa: mfa, extra: extra, services: services);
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

    private static async Task<string> GetAsync(HttpClient client, string url, string cookie)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {response.Headers.Location}");
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
