using System.Net;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using AdminKit.StoreBilling;
using AdminKit.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using StoreBilling.Entitlements;

namespace AdminKit.IntegrationTests.Billing;

/// <summary>
/// Catalog edits on the StoreBilling EF Core store with the real authorization, unit of work and
/// audit log on PostgreSQL (docs/plans/subscriptions.md, PR 2).
/// </summary>
public sealed class BillingCatalogEditTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws('|', a.action, a.target_type, a.reason, r.outcome, r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'billing.%'
        """;

    private static readonly CatalogChange AddExport = new(CatalogItemKind.Feature, CatalogChangeOp.Add) { Key = "export", DisplayName = "Export" };
    private static readonly CatalogChange AddSync = new(CatalogItemKind.Feature, CatalogChangeOp.Add) { Key = "sync" };

    [Fact]
    public async Task Two_admins_change_the_catalog_from_the_same_version_and_the_second_gets_a_conflict()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = await EfHostAsync(db);
        var first = await RoleRows.AdminWithAsync(db, "billing.read", "billing.catalog");
        var second = await RoleRows.AdminWithAsync(db, "billing.read", "billing.catalog");
        await using var a = Circuit(host, first);
        await using var b = Circuit(host, second);
        var serviceA = a.ServiceProvider.GetRequiredService<BillingService>();
        var serviceB = b.ServiceProvider.GetRequiredService<BillingService>();

        var seen = (await serviceA.GetCatalogAsync(default)).Catalog.Version;
        Assert.Equal(seen, (await serviceB.GetCatalogAsync(default)).Catalog.Version);

        var saved = await serviceA.SaveCatalogChangeAsync(AddExport, seen, "ticket 1", default);
        var stale = await serviceB.SaveCatalogChangeAsync(AddSync, seen, "ticket 2", default);

        Assert.Equal(CatalogSaveStatus.Saved, saved.Status);
        Assert.Equal(CatalogSaveStatus.Conflict, stale.Status);
        var stored = (await serviceB.GetCatalogAsync(default)).Catalog;
        Assert.NotEqual(seen, stored.Version);
        Assert.Contains(stored.Features, f => f.Key == "export" && f.DisplayName == "Export");
        Assert.DoesNotContain(stored.Features, f => f.Key == "sync");
        Assert.Equal(3, stored.Features.Count);
        Assert.Equal(
            "billing.catalog.update|billing_catalog|ticket 1|succeeded|ticket 1,billing.catalog.update|billing_catalog|ticket 2|failed|conflict",
            await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(
            """{"op": "add", "item": {"key": "export", "displayName": "Export"}, "kind": "feature"}""",
            await Sql.ScalarAsync(db, "SELECT after::text FROM admin.audit_entries WHERE outcome = 'succeeded' AND action = 'billing.catalog.update'"));

        // The second admin loads again and makes the change on the new version.
        var again = await serviceB.SaveCatalogChangeAsync(AddSync, stored.Version, "ticket 2", default);
        Assert.Equal(CatalogSaveStatus.Saved, again.Status);
        Assert.Equal(4, (await serviceA.GetCatalogAsync(default)).Catalog.Features.Count);
    }

    [Fact]
    public async Task A_catalog_change_without_an_mfa_session_is_denied_and_writes_nothing()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = await EfHostAsync(db);
        var admin = await RoleRows.AdminWithAsync(db, "billing.read", "billing.catalog");
        await using var scope = Circuit(host, admin, mfa: false);
        var service = scope.ServiceProvider.GetRequiredService<BillingService>();
        var version = (await service.GetCatalogAsync(default)).Catalog.Version;

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => service.SaveCatalogChangeAsync(AddExport, version, null, default));

        Assert.Equal("billing.catalog", ex.Permission);
        Assert.Equal(string.Empty, await Sql.ScalarAsync(db, Pairs));
        Assert.Equal(version, (await service.GetCatalogAsync(default)).Catalog.Version);
    }

    [Fact]
    public async Task The_prerender_shows_the_edit_controls_only_to_a_holder_of_billing_catalog()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = await EfHostAsync(db);
        using var client = host.Client();
        var holder = await RoleRows.AdminWithAsync(db, "billing.read", "billing.catalog");
        var reader = await RoleRows.AdminWithAsync(db, "billing.read");

        var edit = await GetAsync(client, "/admin/billing/catalog", host.AdminCookie(holder, mfa: true));
        var read = await GetAsync(client, "/admin/billing/catalog", host.AdminCookie(reader, mfa: true));

        // AdminDataTable starts its load after the first render, so the prerender holds the catalog version and the
        // Add buttons, not the rows and their Change and Remove buttons (the page unit tests check those).
        Assert.Contains("adminkit-billing-version", edit, StringComparison.Ordinal);
        Assert.Contains("data-action=\"billing-add-product\"", edit, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-billing-readonly", edit, StringComparison.Ordinal);
        Assert.Contains("adminkit-billing-version", read, StringComparison.Ordinal);
        Assert.DoesNotContain("data-action=\"billing-add-product\"", read, StringComparison.Ordinal);
    }

    // The rows of the catalog load after the first render, so their Change and Remove buttons exist only on the circuit.
    [Fact]
    public async Task The_row_buttons_on_the_circuit_show_only_to_a_holder_of_billing_catalog()
    {
        var port = CircuitBrowser.FreePort();
        var origin = "http://localhost:" + port;
        await using var host = await SignInHost.CreateAsync(postgres, extra: new Dictionary<string, string?> { ["AdminKit:Billing"] = "ef" }, kestrel: true, kestrelPort: port);
        var (playwright, browser) = await CircuitBrowser.LaunchAsync();
        using var _ = playwright;
        await using var __ = browser;
        var reader = await CircuitBrowser.SignedInPageAsync(browser, origin, host, "reader@example.com", "billing.read");
        var holder = await CircuitBrowser.SignedInPageAsync(browser, origin, host, "holder@example.com", "billing.read", "billing.catalog");

        foreach (var page in new[] { reader, holder })
        {
            await page.GotoAsync(origin + "/admin/billing/catalog");
            await page.Locator("tbody tr").First.WaitForAsync();
        }

        // The Add button renders before the load, so the row buttons are what proves that the rows are there.
        Assert.Equal(0, await reader.Locator("[data-action='billing-edit']").CountAsync());
        Assert.Equal(0, await reader.Locator("[data-action='billing-remove']").CountAsync());
        Assert.Equal(0, await reader.Locator("[data-action='billing-add-product']").CountAsync());
        Assert.True(await holder.Locator("[data-action='billing-edit']").CountAsync() > 0);
        Assert.True(await holder.Locator("[data-action='billing-remove']").CountAsync() > 0);
        Assert.Equal(1, await holder.Locator("[data-action='billing-add-product']").CountAsync());
    }

    [Fact]
    public async Task B7_a_host_without_the_StoreBilling_tables_does_not_start()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("plain", connectionString: db, extra: new Dictionary<string, string?> { ["AdminKit:Billing"] = "ef", ["AdminKit:BillingTables"] = "false" });

        var ex = Assert.ThrowsAny<Exception>(() => host.CreateClient().Dispose());

        var check = ex as InvalidOperationException ?? Assert.IsType<InvalidOperationException>(Assert.Single(((AggregateException)ex).InnerExceptions));
        Assert.StartsWith("AddStoreBilling: the StoreBilling tables cannot be read (PostgresException).", check.Message, StringComparison.Ordinal);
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

    /// <summary>The host with the EF Core store; the host creates the tables of <see cref="TestBillingDbContext"/> at start (TestBillingTables).</summary>
    private static Task<TestHostFactory> EfHostAsync(string db)
    {
        var host = PipelineHost.Create("plain", connectionString: db, extra: new Dictionary<string, string?> { ["AdminKit:Billing"] = "ef" });
        host.CreateClient().Dispose();
        return Task.FromResult(host);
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
