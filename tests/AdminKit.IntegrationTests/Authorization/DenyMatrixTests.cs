using System.Net;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Shell;
using AdminKit.TestModule;

namespace AdminKit.IntegrationTests.Authorization;

public sealed class DenyMatrixTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    /// <summary>Every routable admin page of this PR. A new page without a case fails the matrix.</summary>
    internal static readonly IReadOnlyList<DenyCase> Cases =
    [
        new(typeof(Dashboard), "/"),
        new(typeof(AccessDenied), "/access-denied"),
        new(typeof(NotFound), "/not-found"),
        new(typeof(Login), "/login"),
        new(typeof(LoginMfa), "/login/mfa"),
        new(typeof(LoginRecovery), "/login/recovery"),
        new(typeof(LoginEnroll), "/login/enroll"),
        new(typeof(Logout), "/logout"),
        new(typeof(ModuleReadPage), "/module/read"),
        new(typeof(ModuleSecretPage), "/module/secret"),
    ];

    [Fact]
    public async Task Every_admin_page_denies_without_its_permission_and_opens_with_it()
    {
        // A session without MFA exists only with SensitivePermissionsOnly (Required ends it), so the
        // matrix runs there and checks that a sensitive page needs MFA.
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true, mfa: AdminMfaPolicy.SensitivePermissionsOnly);

        await AdminDenyMatrix.RunAsync(host, db, Cases);
    }

    [Fact]
    public async Task The_host_default_policy_is_not_combined_into_a_permission_page()
    {
        // Scenario jwt: the default policy needs a JWT with a sub claim. The admin has no JWT.
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, TestModulePermissions.Read);

        using var response = await client.GetAsync("/admin/module/read", host.AdminCookie(admin, mfa: true));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("ModuleReadPage", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_built_in_role_Admin_gets_the_permissions_granted_to_it()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true);
        using var client = host.Client();
        var admin = Guid.NewGuid();
        await RoleRows.AssignAsync(db, admin, AdminKit.Authorization.AdminBuiltInRoleIds.Admin);

        using var read = await client.GetAsync("/admin/module/read", host.AdminCookie(admin, mfa: true));
        using var secret = await client.GetAsync("/admin/module/secret", host.AdminCookie(admin, mfa: true));

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, secret.StatusCode);
    }

    [Fact]
    public async Task The_access_denied_page_says_when_mfa_is_needed()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true);
        using var client = host.Client();
        var cookie = host.AdminCookie(Guid.NewGuid(), mfa: true);

        var plain = await (await client.GetAsync("/admin/access-denied", cookie)).Content.ReadAsStringAsync();
        var mfa = await (await client.GetAsync("/admin/access-denied?reason=mfa", cookie)).Content.ReadAsStringAsync();

        Assert.Contains("You do not have the permission to open this page.", plain, StringComparison.Ordinal);
        Assert.Contains("This action needs a session with two-factor sign-in.", mfa, StringComparison.Ordinal);
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
