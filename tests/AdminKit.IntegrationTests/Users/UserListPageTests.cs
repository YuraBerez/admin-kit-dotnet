using System.Net;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.TestModule;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Users;

public sealed class UserListPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_prerender_shows_the_users_of_the_type_and_never_a_user_of_another_type()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "users.customer.read", "users.partner.read");

        var html = await GetAsync(client, "/admin/users/customer", host.AdminCookie(admin, mfa: true));

        Assert.Contains("Ada Customer", html, StringComparison.Ordinal);
        Assert.Contains("Bob Customer", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Pat Partner", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Quinn Partner", html, StringComparison.Ordinal);
        Assert.Contains("href=\"users/customer/details?id=c%2F2%2Bx\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://example.com/ada\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"javascript:", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_permission_of_the_type_the_prerender_renders_no_user_and_the_store_is_not_called()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var data = host.Services.GetRequiredService<FakeUserData>();
        var admin = await RoleRows.AdminWithAsync(db, "users.partner.read");

        var html = await GetAsync(client, "/admin/users/customer", host.AdminCookie(admin, mfa: true));

        Assert.Contains("adminkit-route-denied", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ada@example.com", html, StringComparison.Ordinal);
        Assert.DoesNotContain(data.Calls, c => c.Type == "customer");
    }

    [Fact]
    public async Task The_query_string_filters_the_list_and_never_holds_a_search_text()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var data = host.Services.GetRequiredService<FakeUserData>();
        var admin = await RoleRows.AdminWithAsync(db, "users.customer.read");

        var html = await GetAsync(client, "/admin/users/customer?status=blocked&f.plan=free&search=ada&f.note=x", host.AdminCookie(admin, mfa: true));

        Assert.Contains("Bob Customer", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada Customer", html, StringComparison.Ordinal);
        Assert.True(data.LastQuery!.Blocked);
        Assert.Equal("free", data.LastQuery.Filters["plan"]);
        Assert.Null(data.LastQuery.Search);
        Assert.False(data.LastQuery.Filters.ContainsKey("note"));
    }

    [Fact]
    public async Task The_store_call_of_the_prerender_sees_the_acting_admin_and_the_request_ip()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var data = host.Services.GetRequiredService<FakeUserData>();
        var admin = await RoleRows.AdminWithAsync(db, "users.customer.read");

        await GetAsync(client, "/admin/users/customer", host.AdminCookie(admin, mfa: true));

        var call = Assert.Single(data.Calls);
        Assert.Equal(admin.ToString(), call.ActorId);
        Assert.Equal(AdminKit.TestHost.Program.TestRemoteIp, call.RemoteIp);
        Assert.Equal(data.Created, data.Disposed);
    }

    [Fact]
    public async Task The_built_in_role_Manager_reads_users_and_the_menu_shows_only_the_types_the_admin_may_read()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        var manager = Guid.NewGuid();
        await RoleRows.AssignAsync(db, manager, AdminBuiltInRoleIds.Manager);
        var customersOnly = await RoleRows.AdminWithAsync(db, "users.customer.read");

        var managerList = await GetAsync(client, "/admin/users/partner", host.AdminCookie(manager, mfa: true));
        var menu = await GetAsync(client, "/admin/", host.AdminCookie(customersOnly, mfa: true));

        Assert.Contains("Pat Partner", managerList, StringComparison.Ordinal);
        Assert.Contains("href=\"users/customer\"", menu, StringComparison.Ordinal);
        Assert.Contains(">Customers<", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"users/partner\"", menu, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_failure_shows_an_error_in_the_page()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();
        host.Services.GetRequiredService<FakeUserData>().Throw = new InvalidOperationException("store down");
        var admin = await RoleRows.AdminWithAsync(db, "users.customer.read");

        var html = await GetAsync(client, "/admin/users/customer", host.AdminCookie(admin, mfa: true));

        Assert.Contains("adminkit-users-error", html, StringComparison.Ordinal);
        Assert.DoesNotContain("store down", html, StringComparison.Ordinal);
        Assert.Contains(host.Log.Entries, e => e.Message.Contains("The user store of type 'customer' failed in search", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/admin/users/vendor")]
    [InlineData("/admin/users/Customer")]
    public async Task An_unknown_type_gives_the_not_found_content(string url)
    {
        var db = await MigratedDatabaseAsync();
        await using var host = Host(db);
        using var client = host.Client();

        var html = await GetAsync(client, url, host.AdminCookie(await RoleRows.SuperAdminAsync(db), mfa: true));

        Assert.Contains("adminkit-route-not-found", html, StringComparison.Ordinal);
        Assert.Contains("The page does not exist.", html, StringComparison.Ordinal);
        Assert.Empty(host.Services.GetRequiredService<FakeUserData>().Calls);
    }

    private static TestHostFactory Host(string db) =>
        PipelineHost.Create("plain", connectionString: db, extra: DenyMatrixTests.UserStores);

    private static async Task<string> GetAsync(HttpClient client, string url, string cookie)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"{url}: {(int)response.StatusCode} {response.Headers.Location}");
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
