using System.Net;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.StoreBilling;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Billing;

/// <summary>The dead-letter page in the real test host with a host dead-letter store (docs/plans/subscriptions.md, PR 4).</summary>
public sealed class BillingDeadLetterTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_manager_opens_the_dead_letters_from_the_menu_and_sees_the_host_rows()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("plain", connectionString: db, extra: Billing);
        using var client = host.Client();
        var manager = Guid.NewGuid();
        await RoleRows.AssignAsync(db, manager, AdminBuiltInRoleIds.Manager);
        var cookie = host.AdminCookie(manager, mfa: true);

        var dashboard = await (await client.GetAsync("/admin/", cookie)).Content.ReadAsStringAsync();
        using var response = await client.GetAsync("/admin/billing/dead-letters", cookie);
        var page = await response.Content.ReadAsStringAsync();

        Assert.Contains("billing/dead-letters", dashboard, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("data-id=\"dl-apple\"", page, StringComparison.Ordinal);
        Assert.Contains("data-id=\"dl-google\"", page, StringComparison.Ordinal);
        Assert.Contains("No grant for the original transaction.", page, StringComparison.Ordinal);
        Assert.Contains("2026-12-01 08:00 UTC", page, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-billing-error", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_store_is_scoped()
    {
        using var host = PipelineHost.Create("plain", extra: Billing);
        using var client = host.CreateClient();

        using var one = host.Services.CreateScope();
        using var two = host.Services.CreateScope();
        Assert.NotSame(one.ServiceProvider.GetRequiredService<IAdminBillingDeadLetterStore>(), two.ServiceProvider.GetRequiredService<IAdminBillingDeadLetterStore>());
    }

    private static readonly Dictionary<string, string?> Billing = new() { ["AdminKit:Billing"] = "true" };

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }
}
