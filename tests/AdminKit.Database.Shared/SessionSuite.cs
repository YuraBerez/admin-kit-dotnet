using System.Security.Claims;
using AdminKit.Accounts;
using AdminKit.Data;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>The stored admin sessions on one provider: the registry, the list and the forced sign-out.</summary>
public abstract class SessionSuite(IAdminDatabase database)
{
    [Fact]
    public async Task A_started_session_is_active_listed_and_ended_by_a_revoke()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var stamp = await StampAsync(host, admin);
        var (current, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var registry = host.Get<IAdminSessionRegistry>();
        await registry.StartAsync(Start(current, admin, stamp, "Chrome on macOS"), default);
        await registry.StartAsync(Start(other, admin, stamp, "Firefox on Windows"), default);
        using var scope = As(host, admin, current);
        var sessions = scope.ServiceProvider.GetRequiredService<IAdminSessionService>();

        var list = await sessions.ListAsync();
        Assert.Equal(new[] { current, other }.Order(), list.Select(s => s.Id).Order());
        Assert.Equal(current, Assert.Single(list, s => s.IsCurrent).Id);
        Assert.True(await registry.IsActiveAsync(other, admin, default));
        Assert.False(await registry.IsActiveAsync(other, Guid.NewGuid(), default));

        await sessions.RevokeAsync(other);

        Assert.False(await registry.IsActiveAsync(other, admin, default));
        Assert.Equal([current], (await sessions.ListAsync()).Select(s => s.Id));
        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.AuditEntries.CountAsync(e => e.Action == "admins.session.revoke"));
    }

    [Fact]
    public async Task Revoke_all_ends_the_other_sessions_and_a_new_stamp_ends_the_listing_of_the_old_ones()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var stamp = await StampAsync(host, admin);
        var registry = host.Get<IAdminSessionRegistry>();
        var (current, a, b, old) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var id in new[] { current, a, b })
        {
            await registry.StartAsync(Start(id, admin, stamp, "Safari on iOS"), default);
        }

        await registry.StartAsync(Start(old, admin, "an-old-stamp", "Safari on iOS"), default);
        using var scope = As(host, admin, current);
        var sessions = scope.ServiceProvider.GetRequiredService<IAdminSessionService>();

        Assert.Equal(2, await sessions.RevokeAllAsync());

        Assert.Equal([current], (await sessions.ListAsync()).Select(s => s.Id));
        Assert.True(await registry.IsActiveAsync(current, admin, default));
        Assert.False(await registry.IsActiveAsync(a, admin, default));
    }

    [Fact]
    public async Task Continue_moves_a_live_session_to_the_new_stamp_and_refuses_an_ended_one()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var registry = host.Get<IAdminSessionRegistry>();
        var (live, ended, expired) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await registry.StartAsync(Start(live, admin, "s1", "Edge on Windows"), default);
        await registry.StartAsync(Start(ended, admin, "s1", "Edge on Windows"), default);
        await registry.StartAsync(Start(expired, admin, "s1", "Edge on Windows") with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, default);
        await host.InUnitAsync((c, ct) => c.Sessions.Where(s => s.Id == ended).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow), ct));

        Assert.True(await registry.ContinueAsync(live, "s2", default));
        Assert.False(await registry.ContinueAsync(ended, "s2", default));
        Assert.False(await registry.ContinueAsync(expired, "s2", default));

        await using var context = await host.ContextAsync();
        Assert.Equal("s2", await context.Sessions.Where(s => s.Id == live).Select(s => s.SecurityStamp).SingleAsync());
        Assert.False(await registry.IsActiveAsync(expired, admin, default));
        Assert.False(await registry.IsActiveAsync(Guid.NewGuid(), admin, default));
    }

    [Fact]
    public async Task Deleting_the_admin_deletes_its_sessions()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        await host.Get<IAdminSessionRegistry>().StartAsync(Start(Guid.CreateVersion7(), admin, "s1", "Chrome on Linux"), default);

        await host.InUnitAsync((c, ct) => c.Admins.Where(a => a.Id == admin).ExecuteDeleteAsync(ct));

        await using var context = await host.ContextAsync();
        Assert.Empty(await context.Sessions.ToListAsync());
    }

    private static AdminSessionStart Start(Guid id, Guid admin, string stamp, string device) =>
        new(id, admin, stamp, device, "203.0.113.0", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(8));

    private static async Task<string> StampAsync(DatabaseHost host, Guid admin)
    {
        await using var context = await host.ContextAsync();
        return await context.Admins.Where(a => a.Id == admin).Select(a => a.SecurityStamp).SingleAsync();
    }

    private static IServiceScope As(DatabaseHost host, Guid admin, Guid session)
    {
        var scope = host.Host.Services.CreateScope();
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, admin.ToString()),
            new Claim(AdminClaims.Amr, AdminClaims.Password),
            new Claim(AdminClaims.Amr, AdminClaims.Mfa),
            new Claim(AdminClaims.SessionId, session.ToString()),
        };
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return scope;
    }
}
