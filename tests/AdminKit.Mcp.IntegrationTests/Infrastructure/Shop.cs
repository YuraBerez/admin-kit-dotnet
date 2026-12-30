using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.IntegrationTests.Infrastructure;

/// <summary>A customer: the card number is sensitive, and MCP may update the row but not reveal it.</summary>
public sealed class Customer
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? CardNumber { get; set; }

    public long Version { get; set; }
}

/// <summary>An order: the secret is sensitive, and MCP may update the row and reveal it.</summary>
public sealed class Order
{
    public int Id { get; set; }

    public string Number { get; set; } = string.Empty;

    public string? Secret { get; set; }

    public long Version { get; set; }
}

/// <summary>A product with a <c>byte[]</c> row version (<c>rowversion</c> on SQL Server).</summary>
public sealed class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}

/// <summary>The host context of the suite.</summary>
public sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Customer>().Property(c => c.Id).ValueGeneratedNever();
        modelBuilder.Entity<Order>().Property(o => o.Id).ValueGeneratedNever();
        modelBuilder.Entity<Product>().Property(p => p.Id).ValueGeneratedNever();
        modelBuilder.Entity<Customer>().Property(c => c.Version).IsConcurrencyToken();
        modelBuilder.Entity<Order>().Property(o => o.Version).IsConcurrencyToken();
    }
}

/// <summary>The entity registrations and the MCP opt-ins of the suite.</summary>
internal static class Shop
{
    public const string CardMarker = "4111-CARD-MARKER";
    public const string SecretMarker = "order-secret-marker";

    public static AdminKitBuilder AddShop(this AdminKitBuilder kit) => kit
        .AddEntity<ShopDb, Customer>("customers", e =>
        {
            e.DisplayName = "Customers";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Title(c => c.Name);
            e.Column(c => c.Name);
            e.Column(c => c.CardNumber);
            e.Sensitive(c => c.CardNumber);
            e.Field(c => c.Name);
            e.Field(c => c.CardNumber);
        })
        .AddEntity<ShopDb, Order>("orders", e =>
        {
            e.DisplayName = "Orders";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update | AdminEntityOperations.Export;
            e.Title(o => o.Number);
            e.Column(o => o.Number).Sort();
            e.Field(o => o.Number);
            e.Field(o => o.Secret).Sensitive();
        })
        .AddEntity<ShopDb, Product>("products", e =>
        {
            e.DisplayName = "Products";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
            e.Column(p => p.Name);
            e.Field(p => p.Name);
        });

    /// <summary>Customers: update without <c>RevealSensitive()</c>. Orders: update and reveal. Products: update.</summary>
    public static void Options(AdminMcpOptions m)
    {
        m.Entity("customers", e => e.AllowUpdate());
        m.Entity("orders", e => e.AllowUpdate().RevealSensitive());
        m.Entity("products", e => e.AllowUpdate());
    }
}
