using Microsoft.EntityFrameworkCore;

namespace AdminKit.Sample;

/// <summary>The customers of the sample application, in the schema <c>sample</c> (not the AdminKit schema).</summary>
public sealed class SampleDbContext(DbContextOptions<SampleDbContext> options) : DbContext(options)
{
    /// <summary>The customers.</summary>
    public DbSet<Customer> Customers => Set<Customer>();

    /// <summary>The products (an entity in the admin, see <c>AddEntity</c> in Program.cs).</summary>
    public DbSet<Product> Products => Set<Product>();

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
        modelBuilder.Entity<Product>(product =>
        {
            product.ToTable("products");
            product.Property(p => p.Name).HasMaxLength(200);
            product.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            product.Property(p => p.Attributes).HasColumnType("jsonb");
            product.HasMany(p => p.Variants).WithOne().HasForeignKey(v => v.ProductId);

            // The concurrency token: the PostgreSQL system column xmin, which changes on every update of the
            // row. A save with a stale value is a conflict, in the edit form and in update_row over MCP.
            product.Property(p => p.Version).IsRowVersion();
        });
        modelBuilder.Entity<ProductVariant>().ToTable("product_variants");
    }
}

/// <summary>The sale status of a product.</summary>
public enum ProductStatus
{
    /// <summary>Not for sale yet.</summary>
    Draft,

    /// <summary>For sale.</summary>
    Active,

    /// <summary>Not for sale any more.</summary>
    Retired,
}

/// <summary>A product of the sample application.</summary>
public sealed class Product
{
    /// <summary>The ID.</summary>
    public int Id { get; set; }

    /// <summary>The name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The sale status.</summary>
    public ProductStatus Status { get; set; }

    /// <summary>The price.</summary>
    public decimal Price { get; set; }

    /// <summary>Free attributes as JSON.</summary>
    public string? Attributes { get; set; }

    /// <summary>The purchase price: only admins that may change products see it.</summary>
    public decimal? PurchasePrice { get; set; }

    /// <summary>The time of the last change.</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The variants.</summary>
    public List<ProductVariant> Variants { get; set; } = [];

    /// <summary>The row version (PostgreSQL <c>xmin</c>): every update changes it.</summary>
    public uint Version { get; set; }
}

/// <summary>A variant of a product.</summary>
public sealed class ProductVariant
{
    /// <summary>The ID.</summary>
    public int Id { get; set; }

    /// <summary>The product.</summary>
    public int ProductId { get; set; }

    /// <summary>The stock keeping unit.</summary>
    public string Sku { get; set; } = string.Empty;

    /// <summary>The units in stock.</summary>
    public int Stock { get; set; }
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
