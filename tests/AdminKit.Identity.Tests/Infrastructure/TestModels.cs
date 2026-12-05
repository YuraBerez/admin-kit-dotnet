using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Identity.Tests.Infrastructure;

/// <summary>The test user: two user types (Kind) share one table.</summary>
public sealed class TestAppUser : IdentityUser
{
    public string Kind { get; set; } = "customer";

    public string? Country { get; set; }

    public DateTimeOffset? CreatedAt { get; set; }

    public int Score { get; set; }

    public string Code { get; } = "fixed";

    /// <summary>A computed property: EF Core does not map it to a column.</summary>
    public string FullName => $"{Kind}:{UserName}";

    public ICollection<IdentityUserRole<string>> UserRoles { get; } = [];
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<TestAppUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("app");
        builder.Entity<TestAppUser>().Ignore(u => u.Code);
        builder.Entity<TestAppUser>().HasMany(u => u.UserRoles).WithOne().HasForeignKey(r => r.UserId).IsRequired();
    }
}

public sealed class IntUser : IdentityUser<int>;

public sealed class IntDbContext(DbContextOptions<IntDbContext> options) : IdentityDbContext<IntUser, IdentityRole<int>, int>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("app");
    }
}

public sealed class GuidUser : IdentityUser<Guid>;

public sealed class GuidDbContext(DbContextOptions<GuidDbContext> options) : IdentityDbContext<GuidUser, IdentityRole<Guid>, Guid>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("app");
    }
}
