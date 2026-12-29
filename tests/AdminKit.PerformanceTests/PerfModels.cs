using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.PerformanceTests;

/// <summary>The host user: the columns that the stats and the list read. No index on any of them, as in a typical host.</summary>
public sealed class PerfUser : IdentityUser
{
    public DateTimeOffset? CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }
}

public sealed class PerfOrder
{
    public int Id { get; set; }

    public string Customer { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public DateTimeOffset PlacedAt { get; set; }
}

public sealed class PerfDbContext(DbContextOptions<PerfDbContext> options) : IdentityDbContext<PerfUser>(options)
{
    public DbSet<PerfOrder> Orders => Set<PerfOrder>();
}
