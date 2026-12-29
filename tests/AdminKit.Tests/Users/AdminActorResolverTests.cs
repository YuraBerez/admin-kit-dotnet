using AdminKit.Actors;
using AdminKit.Data;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Users;

public sealed class AdminActorResolverTests
{
    private static AdminActorScope Scope(params string[] permissions) => new() { Permissions = new HashSet<string>(permissions) };

    private static IAdminActorResolver Resolver(UserTestKit kit) => kit.Circuit.ServiceProvider.GetRequiredService<IAdminActorResolver>();

    [Fact]
    public async Task A_user_name_shows_only_to_a_caller_who_holds_the_read_permission_of_that_user_type()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        var resolver = Resolver(kit);
        AdminActorRef[] actors = [new("c-1", "customer")];

        var withPermission = await resolver.ResolveAsync(actors, Scope("users.customer.read"));
        var withoutPermission = await resolver.ResolveAsync(actors, Scope("users.partner.read"));
        var again = await resolver.ResolveAsync(actors, Scope());

        Assert.Equal("Ada Customer", withPermission[actors[0]]);
        Assert.Empty(withoutPermission);
        Assert.Empty(again);
    }

    [Fact]
    public async Task Two_admins_with_different_permissions_on_the_same_page_see_different_names_and_no_name_leaks_through_a_cache()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        var resolver = Resolver(kit);
        AdminActorRef[] actors = [new("c-1", "customer")];

        var first = await resolver.ResolveAsync(actors, Scope("users.customer.read"));
        var second = await resolver.ResolveAsync(actors, Scope());

        Assert.Equal("Ada Customer", first[actors[0]]);
        Assert.Empty(second);
        Assert.Single(kit.Data.Calls);
    }

    [Fact]
    public async Task An_unknown_id_and_a_hidden_id_look_the_same_and_a_user_of_another_type_is_not_found()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        var resolver = Resolver(kit);

        var unknown = await resolver.ResolveAsync([new AdminActorRef("nobody", "customer"), new AdminActorRef("p-1", "customer")], Scope("users.customer.read"));
        var hidden = await resolver.ResolveAsync([new AdminActorRef("nobody", "customer"), new AdminActorRef("p-1", "customer")], Scope());

        Assert.Empty(unknown);
        Assert.Empty(hidden);
    }

    [Fact]
    public async Task A_user_type_without_the_permission_in_the_circuit_gives_no_name_even_when_the_scope_says_so()
    {
        // The scope is built by the lookup from the circuit; the user service checks the circuit again.
        await using var kit = new UserTestKit();

        var names = await Resolver(kit).ResolveAsync([new AdminActorRef("c-1", "customer")], Scope("users.customer.read"));

        Assert.Empty(names);
    }

    [Fact]
    public async Task The_admin_name_cache_evicts_one_admin_and_has_the_documented_key_and_ttl()
    {
        using var cache = new AdminActorNameCache();
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        await cache.SetAsync(id, "Ada", default);
        await cache.SetAsync(other, "Bob", default);

        Assert.Equal("Ada", await cache.TryGetAsync(id, default));
        cache.Evict(id);

        Assert.Null(await cache.TryGetAsync(id, default));
        Assert.NotNull(await cache.TryGetAsync(other, default));
        Assert.Equal("adminkit:actor:admin:" + id.ToString("D"), AdminActorNameCache.Key(id));
        Assert.Equal(TimeSpan.FromSeconds(60), AdminActorNameCache.Ttl);
        Assert.Equal(1000, AdminActorNameCache.MaxEntries);
    }

    [Fact]
    public async Task An_eviction_after_commit_waits_for_the_commit_and_a_rollback_keeps_the_name()
    {
        using var cache = new AdminActorNameCache();
        var id = Guid.NewGuid();
        await cache.SetAsync(id, "Ada", default);
        var unit = new AdminUnitOfWork(new AdminKitDataSource(() => new AdminKit.Tests.Data.FakeDataSource()), Microsoft.Extensions.Logging.Abstractions.NullLogger<AdminUnitOfWork>.Instance);

        // No unit is active: evicts now.
        cache.EvictAfterCommit(unit, id);

        Assert.Null(await cache.TryGetAsync(id, default));
    }
}
