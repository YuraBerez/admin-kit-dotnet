using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.IntegrationTests.Roles;

namespace AdminKit.IntegrationTests.Accounts;

/// <summary>The default actor resolver on a real database: admin names come in one query, the name is cached 60 s, and a change of the admin evicts it.</summary>
public sealed class ActorNameTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task An_admin_name_is_cached_and_a_deactivation_evicts_it_after_the_commit()
    {
        using var host = await RoleHost.CreateAsync(postgres);
        var superAdmin = await RoleRows.SuperAdminAsync(host.Db);
        var target = Guid.NewGuid();
        await RoleRows.AssignAsync(host.Db, target, AdminKit.Authorization.AdminBuiltInRoleIds.Manager);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET display_name = 'Old Name' WHERE id = @p0", target);
        using var scope = host.As(superAdmin);
        var actor = new AdminActorRef(target.ToString());
        var caller = new AdminActorScope();

        var first = await scope.Actors.ResolveAsync([actor, new AdminActorRef(Guid.NewGuid().ToString()), new AdminActorRef("not-a-guid")], caller);
        await Sql.ExecAsync(host.Db, "UPDATE admin.admins SET display_name = 'New Name' WHERE id = @p0", target);
        var cached = await scope.Actors.ResolveAsync([actor], caller);
        await scope.Admins.DeactivateAsync(target, 1);
        var fresh = await scope.Actors.ResolveAsync([actor], caller);

        Assert.Equal("Old Name", Assert.Single(first).Value);
        Assert.Equal("Old Name", cached[actor]);
        Assert.Equal("New Name", fresh[actor]);
    }
}
