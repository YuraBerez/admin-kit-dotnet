using AdminKit.Identity.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Identity.Tests;

/// <summary>The TKey overload and the canonical ID rule (docs/plans/identity.md, section 5) on PostgreSQL.</summary>
[Collection(PostgresDatabases.Name)]
public sealed class KeyTests(PostgresFixture postgres)
{
    private static readonly Guid UserGuid = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301");

    [Fact]
    public async Task An_int_key_accepts_only_the_canonical_form()
    {
        await using var host = IdentityHost.Create<IntUser, IdentityRole<int>, IntDbContext>(
            await postgres.CreateDatabaseAsync(),
            b => b.AddIdentityUsers<IntUser, int>("member", _ => true, o => o.Type.DisplayName = "Members"));
        await host.SeedAsync<IntDbContext>(db => db.Users.Add(new IntUser { Id = 26, UserName = "zed", NormalizedUserName = "ZED" }));

        Assert.Empty(host.StartErrors());
        Assert.Equal("26", (await host.FindAsync("member", "26"))!.Id);
        foreach (var id in new[] { "0x1A", "#1A", "+26", "026", " 26", "26 ", "1A", "99999999999", "-0" })
        {
            Assert.Null(await host.FindAsync("member", id));
        }

        Assert.Equal(["26"], (await host.SearchAsync("member", new AdminUserQuery { Search = "26" })).Ids());
        Assert.Empty((await host.SearchAsync("member", new AdminUserQuery { Search = "026" })).Items);
    }

    [Fact]
    public async Task A_guid_key_accepts_only_the_canonical_form()
    {
        await using var host = IdentityHost.Create<GuidUser, IdentityRole<Guid>, GuidDbContext>(
            await postgres.CreateDatabaseAsync(),
            b => b.AddIdentityUsers<GuidUser, Guid>("member", _ => true, o => o.Type.DisplayName = "Members"));
        await host.SeedAsync<GuidDbContext>(db => db.Users.Add(new GuidUser { Id = UserGuid, UserName = "zed", NormalizedUserName = "ZED" }));

        var id = UserGuid.ToString();
        Assert.Equal(id, (await host.FindAsync("member", id))!.Id);
        Assert.Null(await host.FindAsync("member", id.ToUpperInvariant()));
        Assert.Null(await host.FindAsync("member", "{" + id + "}"));
        Assert.Null(await host.FindAsync("member", UserGuid.ToString("N")));
        Assert.Null(await host.FindAsync("member", "not-a-guid"));
    }

    [Theory]
    [InlineData("26", true)]
    [InlineData("0", true)]
    [InlineData("-5", true)]
    [InlineData("0x1A", false)]
    [InlineData("+26", false)]
    [InlineData("", false)]
    public void The_int_parser(string text, bool ok) => Assert.Equal(ok, AdminIdentityKey<int>.TryParse(text, out _));

    [Fact]
    public void A_string_key_over_200_characters_is_refused()
    {
        Assert.True(AdminIdentityKey<string>.TryParse(new string('a', 200), out _));
        Assert.False(AdminIdentityKey<string>.TryParse(new string('a', 201), out _));
        Assert.False(AdminIdentityKey<string>.TryParse(null, out _));
    }
}

/// <summary>A queryable Identity store in memory: the store uses the sync LINQ path.</summary>
public sealed class MemoryStoreReadTests
{
    [Fact]
    public async Task Reads_from_a_store_in_memory()
    {
        using var host = IdentityHost.Create(
            "Host=localhost",
            s => s.AddSingleton<MemoryUsers>().AddIdentityCore<TestAppUser>().AddUserStore<QueryableMemoryUserStore>(),
            b => b.AddIdentityUsers<TestAppUser>("customer", u => u.Kind == "customer", o =>
            {
                o.Type.DisplayName = "Customers";
                o.Type.Capabilities = AdminUserCapabilities.None;
            }));
        var data = host.Services.GetRequiredService<MemoryUsers>();
        data.Users.AddRange(Seed.User("c1", "alice", "alice@example.com"), Seed.User("c2", "bob", "bob@example.com"), Seed.User("p1", "alina", "alina@example.com", kind: "partner"));

        var all = await host.SearchAsync("customer", new AdminUserQuery { PageSize = 1 });
        var search = await host.SearchAsync("customer", new AdminUserQuery { Search = "ali" });

        Assert.Empty(host.StartErrors());
        Assert.Equal(2, all.TotalCount);
        Assert.Equal(["c1"], all.Ids());
        Assert.True(all.HasMore);
        Assert.Equal(["c1"], search.Ids());
        Assert.NotNull(await host.FindAsync("customer", "c2"));
        Assert.Null(await host.FindAsync("customer", "p1"));
    }
}
