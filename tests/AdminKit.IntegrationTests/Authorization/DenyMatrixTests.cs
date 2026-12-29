using System.Net;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Shell;
using AdminKit.StoreBilling.Pages;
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
        new(typeof(RoleList), "/roles"),
        new(typeof(AdminList), "/admins"),
        new(typeof(AdminInvite), "/admins/invite"),
        new(typeof(AdminDetail), "/admins/" + Guid.NewGuid()),
        new(typeof(AdminSessionsPage), "/admins/" + Guid.NewGuid() + "/sessions"),
        new(typeof(SessionsPage), "/profile/sessions"),
        new(typeof(StepUp), "/step-up"),
        new(typeof(Profile), "/profile"),
        new(typeof(ProfileMfa), "/profile/mfa"),
        new(typeof(Setup), "/setup"),
        new(typeof(InviteAccept), "/invite"),
        new(typeof(ResetPassword), "/reset-password"),
        new(typeof(RoleEditor), "/roles/new"),
        new(typeof(RoleEditor), "/roles/" + AdminKit.Authorization.AdminBuiltInRoleIds.Manager),
        new(typeof(RoleEditor), "/roles/" + Guid.NewGuid()),
        new(typeof(AuditLog), "/audit"),
        new(typeof(AuditLog), "/audit?outcome=unknown&entry=1"),
        new(typeof(ModuleReadPage), "/module/read"),
        new(typeof(ModuleSecretPage), "/module/secret"),
        new(typeof(UserList), "/users/customer", "customer"),
        new(typeof(UserList), "/users/partner?status=blocked&page=2", "partner"),
        new(typeof(UserList), "/users/vendor", "vendor"),
        new(typeof(UserList), "/users/Customer", "Customer"),
        new(typeof(UserDetail), "/users/customer/details?id=c-1", "customer"),
        new(typeof(UserDetail), "/users/partner/details?id=p-1", "partner"),
        new(typeof(UserDetail), "/users/vendor/details?id=c-1", "vendor"),
        new(typeof(UserDetail), "/users/Customer/details?id=c-1", "Customer"),
        new(typeof(EntityList), "/entities/product", Entity: "product"),
        new(typeof(EntityList), "/entities/ledger_entry?f.booked_on.min=2026-11-01&page=2", Entity: "ledger_entry"),
        new(typeof(EntityList), "/entities/ledger_line", Entity: "ledger_line"),
        new(typeof(EntityList), "/entities/unknown", Entity: "unknown"),
        new(typeof(EntityList), "/entities/Product", Entity: "Product"),
        new(typeof(EntityDetail), "/entities/product/details?id=00000000-0000-0000-0000-000000000001", Entity: "product"),
        new(typeof(EntityDetail), "/entities/ledger_entry/details?id=1", Entity: "ledger_entry"),
        new(typeof(EntityDetail), "/entities/ledger_line/details?id=1", Entity: "ledger_line"),
        new(typeof(EntityDetail), "/entities/unknown/details?id=1", Entity: "unknown"),
        new(typeof(EntityDetail), "/entities/Product/details?id=1", Entity: "Product"),
        new(typeof(EntityEdit), "/entities/product/edit?id=00000000-0000-0000-0000-000000000001", Entity: "product"),
        new(typeof(EntityEdit), "/entities/ledger_entry/edit?id=1", Entity: "ledger_entry"),
        new(typeof(EntityEdit), "/entities/ledger_line/edit?id=1", Entity: "ledger_line"),
        new(typeof(EntityEdit), "/entities/unknown/edit?id=1", Entity: "unknown"),
        new(typeof(EntityEdit), "/entities/Product/edit?id=1", Entity: "Product"),
        new(typeof(EntityNew), "/entities/product/new", Entity: "product"),
        new(typeof(EntityNew), "/entities/ledger_entry/new", Entity: "ledger_entry"),
        new(typeof(EntityNew), "/entities/ledger_line/new", Entity: "ledger_line"),
        new(typeof(EntityList), "/entities/supplier", Entity: "supplier"),
        new(typeof(EntityDetail), "/entities/supplier/details?id=00000000-0000-0000-0000-00000000a001", Entity: "supplier"),
        new(typeof(EntityEdit), "/entities/supplier/edit?id=00000000-0000-0000-0000-00000000a001", Entity: "supplier"),
        new(typeof(EntityNew), "/entities/supplier/new", Entity: "supplier"),
        new(typeof(EntityList), "/entities/supplier_contact", Entity: "supplier_contact"),
        new(typeof(EntityDetail), "/entities/supplier_contact/details?id=1", Entity: "supplier_contact"),
        new(typeof(EntityEdit), "/entities/supplier_contact/edit?id=1", Entity: "supplier_contact"),
        new(typeof(EntityNew), "/entities/supplier_contact/new", Entity: "supplier_contact"),
        new(typeof(EntityNew), "/entities/unknown/new", Entity: "unknown"),
        new(typeof(EntityNew), "/entities/Product/new", Entity: "Product"),
        new(typeof(CatalogPage), "/billing/catalog"),
        new(typeof(DeadLettersPage), "/billing/dead-letters"),
    ];

    [Fact]
    public async Task Every_admin_page_denies_without_its_permission_and_opens_with_it()
    {
        // A session without MFA exists only with SensitivePermissionsOnly (Required ends it), so the
        // matrix runs there and checks that a sensitive page needs MFA.
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true, mfa: AdminMfaPolicy.SensitivePermissionsOnly, extra: UserStoresAndBilling);

        await AdminDenyMatrix.RunAsync(host, db, Cases);
    }

    internal static readonly IReadOnlyDictionary<string, string?> UserStores = new Dictionary<string, string?> { ["AdminKit:UserStores"] = "true" };

    /// <summary>The user stores, the billing module (in-memory StoreBilling store) and the test entities, so the matrix also covers the billing and entity pages.</summary>
    internal static readonly IReadOnlyDictionary<string, string?> UserStoresAndBilling = new Dictionary<string, string?> { ["AdminKit:UserStores"] = "true", ["AdminKit:Billing"] = "true", ["AdminKit:Entities"] = "true" };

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

    [Fact]
    public async Task The_roles_pages_render_for_a_SuperAdmin_with_mfa()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, testModule: true);
        using var client = host.Client();
        var cookie = host.AdminCookie(await RoleRows.SuperAdminAsync(db), mfa: true);

        var list = await (await client.GetAsync("/admin/roles", cookie)).Content.ReadAsStringAsync();
        var manager = await (await client.GetAsync("/admin/roles/" + AdminKit.Authorization.AdminBuiltInRoleIds.Manager, cookie)).Content.ReadAsStringAsync();
        var create = await (await client.GetAsync("/admin/roles/new", cookie)).Content.ReadAsStringAsync();

        // AdminDataTable starts its load after the first render, so the prerender holds the page shell and the
        // "new role" action, not the rows; the rows load on the first circuit render.
        Assert.Contains("data-action=\"new-role\"", list, StringComparison.Ordinal);
        Assert.Contains("Built in: AdminKit sets the permissions of this role.", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-form-actions", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-role-name", manager, StringComparison.Ordinal);
        Assert.DoesNotContain("data-action=\"delete\"", manager, StringComparison.Ordinal);
        Assert.Contains("data-permission=\"module.read\"", create, StringComparison.Ordinal);
        Assert.DoesNotContain("data-permission=\"roles.manage\"", create, StringComparison.Ordinal);
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
