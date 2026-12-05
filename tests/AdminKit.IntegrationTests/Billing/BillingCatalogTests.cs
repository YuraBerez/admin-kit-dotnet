using System.Net;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.IntegrationTests.Billing;

/// <summary>The billing module in the real test host with StoreBilling (docs/plans/subscriptions.md, PR 1).</summary>
public sealed class BillingCatalogTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public void B5_without_StoreBilling_the_start_fails_with_the_fix()
    {
        using var host = PipelineHost.Create("plain", extra: Billing("module-only"));

        var ex = Assert.Throws<OptionsValidationException>(() => host.CreateClient().Dispose());

        Assert.Contains(ex.Failures, f => f.Contains("AddStoreBilling: IEntitlementService and IEntitlementStore are not registered", StringComparison.Ordinal));
    }

    [Fact]
    public void The_module_registers_its_permissions_menu_and_page()
    {
        using var host = PipelineHost.Create("plain", extra: Billing("true"));
        using var client = host.CreateClient();

        var registry = host.Services.GetRequiredService<AdminPermissionRegistry>();
        Assert.Empty(registry.Errors);
        Assert.False(registry.Find("billing.read")!.Sensitive);
        Assert.True(registry.Find("billing.grant")!.Sensitive);
        Assert.True(registry.Find("billing.catalog")!.Sensitive);
        Assert.Contains(registry.Pages.Keys, p => p == typeof(AdminKit.StoreBilling.Pages.CatalogPage));
        var catalog = host.Services.GetRequiredService<AdminModuleCatalog>();
        Assert.NotNull(catalog.Find("billing"));
    }

    [Fact]
    public async Task A_manager_opens_the_catalog_of_the_in_memory_store_from_the_menu()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("plain", connectionString: db, extra: Billing("true"));
        using var client = host.Client();
        var manager = Guid.NewGuid();
        await RoleRows.AssignAsync(db, manager, AdminBuiltInRoleIds.Manager);
        var cookie = host.AdminCookie(manager, mfa: true);

        var dashboard = await (await client.GetAsync("/admin/", cookie)).Content.ReadAsStringAsync();
        using var response = await client.GetAsync("/admin/billing/catalog", cookie);
        var page = await response.Content.ReadAsStringAsync();

        Assert.Contains("billing/catalog", dashboard, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("data-product=\"com.example.premium.monthly\"", page, StringComparison.Ordinal);
        Assert.Contains("data-product=\"premium\"", page, StringComparison.Ordinal);
        Assert.Contains("data-key=\"premium\"", page, StringComparison.Ordinal);
        Assert.Contains("data-key=\"offline_maps\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-billing-readonly", page, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-billing-error", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_only_the_in_code_catalog_the_page_is_read_only()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("plain", connectionString: db, extra: Billing("in-code"));
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, "billing.read");

        var page = await (await client.GetAsync("/admin/billing/catalog", host.AdminCookie(admin, mfa: true))).Content.ReadAsStringAsync();

        Assert.Contains("The catalog comes from the application code. Change it there.", page, StringComparison.Ordinal);
        Assert.Contains("data-product=\"com.example.premium.monthly\"", page, StringComparison.Ordinal);
    }

    private static Dictionary<string, string?> Billing(string mode) => new() { ["AdminKit:Billing"] = mode };

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
