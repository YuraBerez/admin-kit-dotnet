using System.Linq.Expressions;
using AdminKit.Entities;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Database.Tests;

/// <summary>The "contains" search of host entities on one provider: case and the escaped characters.</summary>
public abstract class SearchSuite(IAdminDatabase database)
{
    private static readonly string[] Names = ["a[b]%_c", "A[B]%_C", "xa[b]%_cx", "ab%_c", "abxc", "b", "back\\slash"];

    [Theory]
    [InlineData("a[b]%_c", new[] { "a[b]%_c", "A[B]%_C", "xa[b]%_cx" })]
    [InlineData("[b]", new[] { "a[b]%_c", "A[B]%_C", "xa[b]%_cx" })]
    [InlineData("%", new[] { "a[b]%_c", "A[B]%_C", "xa[b]%_cx", "ab%_c" })]
    [InlineData("_c", new[] { "a[b]%_c", "A[B]%_C", "xa[b]%_cx", "ab%_c" })]
    [InlineData("\\", new[] { "back\\slash" })]
    public async Task Contains_search_escapes_like_characters_and_ignores_ascii_case(string text, string[] expected)
    {
        var connectionString = await database.CreateDatabaseAsync();
        var options = new DbContextOptionsBuilder<SearchContext>();
        database.UseHost(options, connectionString);
        await using var context = new SearchContext(options.Options);
        await context.Database.EnsureCreatedAsync();
        context.Items.AddRange(Names.Select(n => new SearchItem { Name = n }));
        await context.SaveChangesAsync();

        var item = Expression.Parameter(typeof(SearchItem), "i");
        var like = Expression.Call(
            AdminEntityExpressions.LikeMethod(context),
            Expression.Property(null, typeof(EF), nameof(EF.Functions)),
            Expression.Property(item, nameof(SearchItem.Name)),
            Expression.Constant(AdminEntityExpressions.LikePattern(text)),
            Expression.Constant("\\"));
        var names = await context.Items.Where(Expression.Lambda<Func<SearchItem, bool>>(like, item)).Select(i => i.Name).ToListAsync();

        Assert.Equal(expected.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
    }

    /// <summary>A host context with one table.</summary>
    public sealed class SearchContext(DbContextOptions<SearchContext> options) : DbContext(options)
    {
        public DbSet<SearchItem> Items => Set<SearchItem>();
    }

    /// <summary>A row of <see cref="SearchContext"/>.</summary>
    public sealed class SearchItem
    {
        public int Id { get; set; }

        public required string Name { get; set; }
    }
}
