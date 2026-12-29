using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests;

/// <summary>A host context with one entity for each concurrency token shape of the start checks.</summary>
public sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public const string NotDeleted = "NotDeleted";

    public DbSet<Product> Products => Set<Product>();

    public DbSet<Note> Notes => Set<Note>();

    public DbSet<Ledger> Ledgers => Set<Ledger>();

    public DbSet<Tagged> Tagged => Set<Tagged>();

    public DbSet<Stamped> Stamped => Set<Stamped>();

    public DbSet<Archived> Archived => Set<Archived>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Ledger>().Property(l => l.Version).IsConcurrencyToken();
        modelBuilder.Entity<Tagged>().Property(t => t.Tag).IsConcurrencyToken();
        modelBuilder.Entity<Stamped>().Property(s => s.Stamp).IsConcurrencyToken();
        modelBuilder.Entity<Archived>().HasQueryFilter(NotDeleted, a => a.DeletedAt == null);
    }
}

/// <summary>A <c>byte[]</c> row version.</summary>
public sealed class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Secret { get; set; }

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}

/// <summary>No concurrency token.</summary>
public sealed class Note
{
    public int Id { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>A nullable <c>long</c> token.</summary>
public sealed class Ledger
{
    public int Id { get; set; }

    public string Memo { get; set; } = string.Empty;

    public long? Version { get; set; }
}

/// <summary>A <c>string</c> token: not supported by the version text.</summary>
public sealed class Tagged
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Tag { get; set; } = string.Empty;
}

/// <summary>A <c>DateTimeOffset</c> token.</summary>
public sealed class Stamped
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset Stamp { get; set; }
}

/// <summary>Soft delete with a named query filter: the entity has the restore action.</summary>
public sealed class Archived
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset? DeletedAt { get; set; }
}
