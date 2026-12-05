using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Identity.Tests.Infrastructure;

/// <summary>
/// A container with AdminKit, ASP.NET Core Identity and the user types of a test. The store of a
/// type is resolved in a new scope, as AdminKit does for every call.
/// </summary>
public sealed class IdentityHost : IAsyncDisposable, IDisposable
{
    private readonly ServiceProvider _provider;

    private IdentityHost(ServiceProvider provider)
    {
        _provider = provider;
    }

    public IServiceProvider Services => _provider;

    /// <summary>A host over an EF Core Identity store on PostgreSQL.</summary>
    public static IdentityHost Create<TUser, TRole, TContext>(string connectionString, Action<AdminKitBuilder> users, bool tokenProviders = true)
        where TUser : class
        where TRole : class
        where TContext : DbContext
    {
        return Create(connectionString, services =>
        {
            services.AddDbContext<TContext>(o => o.UseNpgsql(connectionString));
            var identity = services.AddIdentityCore<TUser>().AddRoles<TRole>().AddEntityFrameworkStores<TContext>();
            if (tokenProviders)
            {
                identity.AddDefaultTokenProviders();
            }
        }, users);
    }

    /// <summary>A host with the Identity registration of the test (for example an in-memory store).</summary>
    public static IdentityHost Create(string connectionString, Action<IServiceCollection> identity, Action<AdminKitBuilder> users)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        identity(services);
        users(services.AddAdminKit(o =>
        {
            o.UseNpgsql(connectionString);
            o.TotpIssuer = "Example Admin";
        }));
        // Token providers need Data Protection. The default key ring (keys in the user profile) can
        // block a test run on a developer machine, so the tests use keys in memory.
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        return new IdentityHost(services.BuildServiceProvider());
    }

    /// <summary>The start errors of AdminKit and of the Identity user types (empty when the host starts).</summary>
    public IReadOnlyList<string> StartErrors()
    {
        try
        {
            _ = _provider.GetRequiredService<IOptions<AdminKitOptions>>().Value;
            return [];
        }
        catch (OptionsValidationException ex)
        {
            return [.. ex.Failures];
        }
    }

    public async Task<T> WithStoreAsync<T>(string key, Func<IAdminUserStore, Task<T>> call)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>(key));
    }

    public Task<AdminUserList> SearchAsync(string key, AdminUserQuery query) =>
        WithStoreAsync(key, s => s.SearchAsync(query, CancellationToken.None));

    public Task<AdminUserDetails?> FindAsync(string key, string id) =>
        WithStoreAsync(key, s => s.FindAsync(id, CancellationToken.None));

    public async Task SeedAsync<TContext>(Action<TContext> seed)
        where TContext : DbContext
    {
        await using var scope = _provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        await db.Database.EnsureCreatedAsync();
        seed(db);
        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    public void Dispose() => _provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
}

/// <summary>The seeded users of the string key tests.</summary>
public static class Seed
{
    public static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    public const string PartnerRoleId = "r-partner";

    public static TestAppUser User(string id, string? userName, string? email, string kind = "customer", string? country = null)
    {
        return new TestAppUser
        {
            Id = id,
            UserName = userName,
            NormalizedUserName = userName?.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email?.ToUpperInvariant(),
            Kind = kind,
            Country = country,
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
            LockoutEnabled = true,
        };
    }

    /// <summary>Eight customers and two partners (in the partner role).</summary>
    public static void Users(AppDbContext db)
    {
        db.Roles.Add(new IdentityRole { Id = PartnerRoleId, Name = "partner", NormalizedName = "PARTNER" });
        var alice = User("c1", "alice", "alice@example.com", country: "de");
        alice.CreatedAt = Now.AddDays(-30);
        alice.Score = 7;
        alice.PhoneNumber = "+15550100";
        alice.PhoneNumberConfirmed = true;
        alice.TwoFactorEnabled = true;
        alice.EmailConfirmed = true;
        var bob = User("c2", "bob", "bob@example.com", country: "de");
        bob.CreatedAt = Now.AddDays(-20);
        bob.LockoutEnd = DateTimeOffset.MaxValue; // Blocked.
        var carol = User("c3", "carol", "carol@example.com", country: "fr");
        carol.CreatedAt = Now.AddDays(-10);
        carol.LockoutEnd = Now.AddYears(1); // A lockout, not a block.
        carol.AccessFailedCount = 3;
        var nameless = User("c8", null, "nameless@example.com");
        db.Users.AddRange(
            alice, bob, carol,
            User("c4", "100%club", "club@example.com", country: "fr"),
            User("c5", "a_b", "ab@example.com"),
            User("c6", "axb", "axb@example.com"),
            User("c7", "100xclub", "xclub@example.com"),
            nameless,
            User("p1", "alina", "alice.partner@example.com", kind: "partner"),
            User("p2", "bobby", "bobby@example.com", kind: "partner"));
        db.UserRoles.AddRange(
            new IdentityUserRole<string> { UserId = "p1", RoleId = PartnerRoleId },
            new IdentityUserRole<string> { UserId = "p2", RoleId = PartnerRoleId });
    }

    /// <summary>The customer type of most tests: a Choice field, a mapped int and the created time.</summary>
    public static void Customers(AdminIdentityUserOptions<TestAppUser> o)
    {
        o.Type.DisplayName = "Customers";
        o.Type.Fields.Add(new AdminUserField
        {
            Key = "country",
            Label = "Country",
            Kind = AdminUserFieldKind.Choice,
            ShowInList = true,
            Filterable = true,
            Sortable = true,
            Choices = [new("de", "Germany"), new("fr", "France")],
        });
        o.Type.Fields.Add(new AdminUserField { Key = "score", Label = "Score", Kind = AdminUserFieldKind.WholeNumber });
        o.MapField("country", u => u.Country).MapField("score", u => u.Score);
        o.CreatedAt = u => u.CreatedAt;
    }

    public static IReadOnlyList<string> Ids(this AdminUserList list) => [.. list.Items.Select(i => i.Id)];
}
