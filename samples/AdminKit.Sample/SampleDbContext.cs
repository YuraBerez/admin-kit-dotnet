using Microsoft.EntityFrameworkCore;

namespace AdminKit.Sample;

/// <summary>The customers of the sample application, in the schema <c>sample</c> (not the AdminKit schema).</summary>
public sealed class SampleDbContext(DbContextOptions<SampleDbContext> options) : DbContext(options)
{
    /// <summary>The customers.</summary>
    public DbSet<Customer> Customers => Set<Customer>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("sample");
        modelBuilder.Entity<Customer>(customer =>
        {
            customer.ToTable("customers");
            customer.Property(c => c.Id).ValueGeneratedOnAdd();
            customer.Property(c => c.Name).HasMaxLength(200);
            customer.Property(c => c.Email).HasMaxLength(320);
            customer.Property(c => c.PendingEmail).HasMaxLength(320);
            customer.Property(c => c.Phone).HasMaxLength(50);
            customer.Property(c => c.Plan).HasMaxLength(20);
            customer.Property(c => c.Version).IsConcurrencyToken();
            customer.HasIndex(c => c.Email).IsUnique();
        });
    }
}

/// <summary>A customer of the sample application.</summary>
public sealed class Customer
{
    /// <summary>The ID.</summary>
    public int Id { get; set; }

    /// <summary>The name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The confirmed email.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>The new email, until the customer confirms it.</summary>
    public string? PendingEmail { get; set; }

    /// <summary>The phone number.</summary>
    public string? Phone { get; set; }

    /// <summary>The plan: <c>free</c> or <c>pro</c>.</summary>
    public string Plan { get; set; } = "free";

    /// <summary>True when the customer wants marketing messages.</summary>
    public bool MarketingOptIn { get; set; }

    /// <summary>True when the customer cannot sign in.</summary>
    public bool IsBlocked { get; set; }

    /// <summary>The time of the registration.</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Counts every change. The edit form sends the value it loaded; a stale value is a conflict.</summary>
    public int Version { get; set; } = 1;
}
