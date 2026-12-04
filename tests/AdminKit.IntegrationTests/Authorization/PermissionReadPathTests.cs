using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Security;
using AdminKit.TestModule;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.IntegrationTests.Authorization;

/// <summary>The two read paths: the database inside a unit of work, the cache (10 seconds) outside it.</summary>
public sealed class PermissionReadPathTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_revoke_denies_the_next_write_of_an_open_scope()
    {
        var (db, roleId, adminId) = await SetUpAsync();
        using var host = Host(db, new ManualTime());
        using var circuit = Scope(host, adminId);
        var authorization = circuit.ServiceProvider.GetRequiredService<IAdminAuthorization>();
        var unitOfWork = circuit.ServiceProvider.GetRequiredService<IAdminUnitOfWork>();
        await unitOfWork.ExecuteAsync(async ct => { await authorization.EnsurePermissionAsync(TestModulePermissions.Read, ct); return true; });

        await RoleRows.RevokeAsync(db, roleId, TestModulePermissions.Read);

        var ex = await Assert.ThrowsAsync<AdminForbiddenException>(() => unitOfWork.ExecuteAsync(async ct =>
        {
            await authorization.EnsurePermissionAsync(TestModulePermissions.Read, ct);
            return true;
        }));
        Assert.Equal(AdminForbiddenReason.MissingPermission, ex.Reason);
    }

    [Fact]
    public async Task Two_hosts_a_revoke_denies_writes_at_once_and_views_after_the_cache_lifetime()
    {
        var (db, roleId, adminId) = await SetUpAsync();
        var timeB = new ManualTime();
        using var hostA = Host(db, new ManualTime());
        using var hostB = Host(db, timeB);
        using var scopeB = Scope(hostB, adminId);
        var authorizationB = scopeB.ServiceProvider.GetRequiredService<IAdminAuthorization>();
        var unitOfWorkB = scopeB.ServiceProvider.GetRequiredService<IAdminUnitOfWork>();

        // A page render on host B caches the set.
        Assert.True(await authorizationB.HasPermissionAsync(TestModulePermissions.Read));

        // Host A removes the permission (the role service of PR 3 does it in a unit with the callback).
        var unitOfWorkA = hostA.Services.GetRequiredService<AdminUnitOfWork>();
        var cacheA = hostA.Services.GetRequiredService<AdminPermissionCache>();
        await unitOfWorkA.ExecuteAsync(async _ =>
        {
            await RoleRows.RevokeAsync(db, roleId, TestModulePermissions.Read);
            cacheA.InvalidateAfterCommit(unitOfWorkA);
            return true;
        });

        // Host B: a view in the lifetime is still allowed (decision Q5); a write is denied at once.
        Assert.True(await authorizationB.HasPermissionAsync(TestModulePermissions.Read));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => unitOfWorkB.ExecuteAsync(async ct =>
        {
            await authorizationB.EnsurePermissionAsync(TestModulePermissions.Read, ct);
            return true;
        }));

        timeB.Now += TimeSpan.FromSeconds(9);
        Assert.True(await authorizationB.HasPermissionAsync(TestModulePermissions.Read));
        timeB.Now += TimeSpan.FromSeconds(1);
        Assert.False(await authorizationB.HasPermissionAsync(TestModulePermissions.Read));
    }

    [Fact]
    public async Task A_change_in_a_unit_that_rolls_back_leaves_the_cache_and_the_generation()
    {
        var (db, roleId, adminId) = await SetUpAsync();
        using var host = Host(db, new ManualTime());
        using var scope = Scope(host, adminId);
        var authorization = scope.ServiceProvider.GetRequiredService<IAdminAuthorization>();
        var unitOfWork = host.Services.GetRequiredService<AdminUnitOfWork>();
        var cache = host.Services.GetRequiredService<AdminPermissionCache>();
        Assert.True(await authorization.HasPermissionAsync(TestModulePermissions.Read));
        var generation = cache.Generation;

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.ExecuteAsync<bool>(async _ =>
        {
            await RoleRows.RevokeAsync(db, roleId, TestModulePermissions.Read);
            cache.InvalidateAfterCommit(unitOfWork);
            throw new InvalidOperationException("the outer work failed");
        }));

        Assert.Equal(generation, cache.Generation);
        Assert.True(cache.TryGet(adminId, out _));
    }

    [Fact]
    public async Task A_deactivated_admin_has_no_permissions()
    {
        var (db, _, adminId) = await SetUpAsync();
        using var host = Host(db, new ManualTime());
        using var scope = Scope(host, adminId);
        var authorization = scope.ServiceProvider.GetRequiredService<IAdminAuthorization>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IAdminUnitOfWork>();

        await RoleRows.DeactivateAsync(db, adminId);

        Assert.False(await unitOfWork.ExecuteAsync(ct => authorization.HasPermissionAsync(TestModulePermissions.Read, ct)));
    }

    [Fact]
    public async Task The_set_inside_a_unit_is_read_in_its_transaction()
    {
        var (db, roleId, adminId) = await SetUpAsync();
        using var host = Host(db, new ManualTime());
        using var scope = Scope(host, adminId);
        var authorization = scope.ServiceProvider.GetRequiredService<IAdminAuthorization>();
        var unitOfWork = host.Services.GetRequiredService<AdminUnitOfWork>();
        var factory = host.Services.GetRequiredService<AdminDbContextFactory>();

        // The delete in the unit is not committed, but the check in the same unit sees it.
        var allowed = await unitOfWork.ExecuteAsync(async ct =>
        {
            await using var context = await factory.CreateAsync(ct);
            context.RolePermissions.Remove(new AdminRolePermission { RoleId = roleId, Permission = TestModulePermissions.Read });
            await context.SaveChangesAsync(ct);
            return await authorization.HasPermissionAsync(TestModulePermissions.Read, ct);
        });

        Assert.False(allowed);
    }

    private async Task<(string Db, Guid RoleId, Guid AdminId)> SetUpAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate")).ExitCode);
        var roleId = await RoleRows.CreateCustomAsync(db, TestModulePermissions.Read);
        var adminId = Guid.NewGuid();
        await RoleRows.AssignAsync(db, adminId, roleId);
        return (db, roleId, adminId);
    }

    private static IHost Host(string db, ManualTime time) => AdminKitHosts.Build(o => o.UseNpgsql(db), services =>
    {
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(new Hosting.AdminKitTestModule(typeof(ModuleReadPage).Assembly,
            [
                new AdminPermissionDefinition(TestModulePermissions.Read, "module", "Read module data"),
                new AdminPermissionDefinition(TestModulePermissions.Secret, "module", "Secret module data", Sensitive: true),
            ]));
    });

    /// <summary>A DI scope with a signed-in admin, as a request or a circuit.</summary>
    private static IServiceScope Scope(IHost host, Guid adminId)
    {
        var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, adminId.ToString())],
                AdminKitAuthentication.Scheme)));
        return scope;
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
