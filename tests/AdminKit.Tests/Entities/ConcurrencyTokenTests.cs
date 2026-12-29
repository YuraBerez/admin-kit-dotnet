using AdminKit.Entities;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Tests.Entities;

/// <summary>The form hands the loaded concurrency token back; it must compare by value for a <c>byte[]</c> (rowversion) token.</summary>
public sealed class ConcurrencyTokenTests
{
    [Fact]
    public void An_equal_byte_array_token_is_accepted_and_becomes_the_original_value()
    {
        using var context = Context();
        var row = Attach(context, [1, 2, 3, 4]);

        var accepted = AdminEntity<VersionedContext, Versioned>.Expect(context, row, [new byte[] { 1, 2, 3, 4 }]);

        Assert.True(accepted);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, context.Entry(row).Property(r => r.Stamp).OriginalValue);
    }

    [Fact]
    public void A_different_byte_array_token_is_a_conflict()
    {
        using var context = Context();
        var row = Attach(context, [1, 2, 3, 4]);

        Assert.False(AdminEntity<VersionedContext, Versioned>.Expect(context, row, [new byte[] { 1, 2, 3, 5 }]));
        Assert.False(AdminEntity<VersionedContext, Versioned>.Expect(context, row, [new byte[] { 1, 2, 3 }]));
    }

    [Fact]
    public void Without_a_version_the_last_write_wins()
    {
        using var context = Context();
        var row = Attach(context, [1, 2, 3, 4]);

        Assert.True(AdminEntity<VersionedContext, Versioned>.Expect(context, row, null));
    }

    private static VersionedContext Context() =>
        new(new DbContextOptionsBuilder<VersionedContext>().UseNpgsql("Host=localhost").Options);

    private static Versioned Attach(VersionedContext context, byte[] stamp)
    {
        var row = new Versioned { Id = 1, Stamp = stamp };
        context.Attach(row);
        return row;
    }

    public sealed class Versioned
    {
        public int Id { get; set; }

        public byte[] Stamp { get; set; } = [];
    }

    public sealed class VersionedContext(DbContextOptions<VersionedContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Versioned>().Property(r => r.Stamp).IsConcurrencyToken();
    }
}
