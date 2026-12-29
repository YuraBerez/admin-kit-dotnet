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
/// The built-in user widgets over the AdminKit.Identity store on PostgreSQL (scenario <c>identity-users</c>):
/// the numbers come from real queries, the type scope and the read permission hold, and a type whose
/// mapping lacks the dates gets only the widgets that its parts allow.
/// </summary>
public sealed class UserWidgetTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_widgets_of_an_Identity_type_count_its_own_users_in_the_database()
    {
        var db = await SeededDatabaseAsync();
        await using var host = PipelineHost.Create("identity-users", connectionString: db, mfa: AdminMfaPolicy.SensitivePermissionsOnly);
        var admin = await RoleRows.AdminWithAsync(db, ["users.customer.read"]);
        await using var scope = Circuit(host, admin);
        var reader = scope.ServiceProvider.GetRequiredService<AdminUserStatsReader>();
        var customer = scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>().Find("customer")!;
        var now = host.Services.GetRequiredService<TimeProvider>().GetUtcNow();

        var created = await reader.NewAsync("users.customer.new", customer);
        var active = await reader.ActiveAsync("users.customer.active", customer);
        var blocked = await reader.BlockedAsync("users.customer.blocked", customer);
        var unconfirmed = await reader.UnconfirmedAsync("users.customer.unconfirmed", customer);
        var latest = await reader.LatestAsync("users.customer.latest", customer);

        // The partner user p1 is in the same table and in no number of the customer type.
        Assert.Equal(3, created.AllTime);
        Assert.Equal(2, created.Last30Days);
        Assert.Equal(30, created.PerDay.Count);
        Assert.Equal(2, created.PerDay.Sum(d => d.Count));
        Assert.Equal(1, active.Day);
        Assert.Equal(2, active.Month);
        Assert.Equal(1, blocked);
        Assert.Equal(1, unconfirmed);
        Assert.Equal(["c3", "c2", "c1"], latest.Select(u => u.Id));
        Assert.True(now > DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task A_type_without_date_mappings_has_only_the_widgets_of_its_parts_and_the_permission_is_checked_before_the_cache()
    {
        var db = await SeededDatabaseAsync();
        await using var host = PipelineHost.Create("identity-users", connectionString: db, mfa: AdminMfaPolicy.SensitivePermissionsOnly);
        var admin = await RoleRows.AdminWithAsync(db, ["users.customer.read", "users.partner.read"]);
        var catalog = host.Services.GetRequiredService<AdminModuleCatalog>();
        await using var scope = Circuit(host, admin);
        var reader = scope.ServiceProvider.GetRequiredService<AdminUserStatsReader>();
        var types = scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>();
        var available = new List<string>();
        foreach (var widget in catalog.Widgets.Where(w => w.Widget.UserStats is not null))
        {
            if (await reader.IsAvailableAsync(widget.Widget.UserStats!))
            {
                available.Add(widget.Id);
            }
        }

        Assert.Equal(
            ["users.customer.active", "users.customer.blocked", "users.customer.latest", "users.customer.new", "users.customer.unconfirmed", "users.partner.blocked", "users.partner.unconfirmed"],
            available.Order(StringComparer.Ordinal));
        Assert.Equal(0, await reader.BlockedAsync("users.partner.blocked", types.Find("partner")!));
        Assert.Equal(1, await reader.BlockedAsync("users.customer.blocked", types.Find("customer")!));

        // The same widget ID and type, another admin without the permission: the cached number stays hidden.
        var other = await RoleRows.AdminWithAsync(db, ["users.partner.read"]);
        await using var otherScope = Circuit(host, other);
        await Assert.ThrowsAsync<AdminForbiddenException>(() => otherScope.ServiceProvider.GetRequiredService<AdminUserStatsReader>().BlockedAsync("users.customer.blocked", types.Find("customer")!));
    }

    private async Task<string> SeededDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        await using var context = new HostIdentityDbContext(new DbContextOptionsBuilder<HostIdentityDbContext>().UseNpgsql(db).Options);
        await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        var now = DateTimeOffset.UtcNow;
        context.Users.AddRange(
            User("c1", "customer", now.AddDays(-100), now.AddDays(-40)),
            User("c2", "customer", now.AddDays(-10), now.AddHours(-30), blocked: true),
            User("c3", "customer", now.AddDays(-2), now.AddHours(-1), confirmed: false),
            User("p1", "partner", now.AddDays(-1), now.AddHours(-1)));
        await context.SaveChangesAsync();
        return db;
    }

    private static HostUser User(string id, string kind, DateTimeOffset created, DateTimeOffset signedIn, bool blocked = false, bool confirmed = true) => new()
    {
        Id = id,
        UserName = id,
        NormalizedUserName = id.ToUpperInvariant(),
        Email = id + "@example.com",
        NormalizedEmail = id.ToUpperInvariant() + "@EXAMPLE.COM",
        EmailConfirmed = confirmed,
        Kind = kind,
        CreatedAt = created.ToUniversalTime(),
        LastSignInAt = signedIn.ToUniversalTime(),
        SecurityStamp = Guid.NewGuid().ToString(),
        ConcurrencyStamp = Guid.NewGuid().ToString(),
        LockoutEnabled = true,
        LockoutEnd = blocked ? DateTimeOffset.MaxValue : null,
    };

    private static AsyncServiceScope Circuit(TestHostFactory host, Guid adminId)
    {
        var scope = host.Services.CreateAsyncScope();
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, adminId.ToString()), new(AdminSessionClaims.AuthenticationMethod, AdminSessionClaims.Mfa)];
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return scope;
    }
}
