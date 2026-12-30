using System.Security.Claims;
using AdminKit.Entities;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>
/// The hard delete of the entity service (the path of the delete in the action bar) on one provider, when the read loads
/// a required dependent: an <c>Include</c> in the base scope or an <c>AutoInclude</c> navigation tracks the dependent.
/// The delete gives in_use, as the database gives when the dependent is not tracked, and changes nothing.
/// </summary>
public abstract class EntityDeleteSuite(IAdminDatabase database)
{
    [Theory]
    [InlineData("included_parent")]
    [InlineData("auto_parent")]
    public async Task A_hard_delete_of_a_row_with_a_loaded_required_dependent_is_in_use_and_changes_nothing(string key)
    {
        await using var fixture = await CreateAsync();
        var rows = fixture.Rows;
        var entity = fixture.Entity(key);

        var inUse = await rows.DeleteAsync(entity, "1", "cleanup");
        var removed = await rows.DeleteAsync(entity, "2", "cleanup");

        Assert.Equal(AdminEntityWriteStatus.InUse, inUse.Status);
        Assert.True(removed.Succeeded);
        var parents = await fixture.ParentIdsAsync(key);
        var children = await fixture.ChildParentIdsAsync(key);
        Assert.Equal(["1"], parents);
        Assert.Equal([1], children);
    }

    private async Task<Fixture> CreateAsync()
    {
        var connectionString = await database.CreateDatabaseAsync();
        var host = await DatabaseHost.CreateAsync(
            database,
            connectionString: connectionString,
            extend: (builder, adminKit) =>
            {
                builder.Services.AddDbContext<FamilyContext>(o => database.UseHost(o, connectionString));
                adminKit
                    .AddEntity<FamilyContext, IncludedParent>("included_parent", e =>
                    {
                        e.DisplayName = "Included parents";
                        e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
                        e.Column(p => p.Name);
                        e.Query(q => q.Include(p => p.Children));
                    })
                    .AddEntity<FamilyContext, AutoParent>("auto_parent", e =>
                    {
                        e.DisplayName = "Auto parents";
                        e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
                        e.Column(p => p.Name);
                    });
            });
        await using (var scope = host.Host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<FamilyContext>();
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            context.AddRange(
                new IncludedParent { Id = 1, Name = "Used", Children = [new IncludedChild { Id = 1 }] },
                new IncludedParent { Id = 2, Name = "Free" },
                new AutoParent { Id = 1, Name = "Used", Children = [new AutoChild { Id = 1 }] },
                new AutoParent { Id = 2, Name = "Free" });
            await context.SaveChangesAsync();
        }

        var admin = await host.CreateAdminAsync();
        return new Fixture(host, admin);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DatabaseHost _host;
        private readonly AsyncServiceScope _scope;

        public Fixture(DatabaseHost host, Guid admin)
        {
            _host = host;
            _scope = host.Host.Services.CreateAsyncScope();
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, admin.ToString()),
                new Claim(AdminClaims.Amr, AdminClaims.Password),
                new Claim(AdminClaims.Amr, AdminClaims.Mfa),
            };
            _scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        }

        public IAdminEntityService Rows => _scope.ServiceProvider.GetRequiredService<IAdminEntityService>();

        public AdminEntity Entity(string key) => _host.Get<AdminEntityCatalog>().Find(key)!;

        public async Task<string[]> ParentIdsAsync(string key)
        {
            await using var scope = _host.Host.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<FamilyContext>();
            var ids = key == "included_parent"
                ? await context.Set<IncludedParent>().AsNoTracking().Select(p => p.Id).OrderBy(id => id).ToListAsync()
                : await context.Set<AutoParent>().AsNoTracking().Select(p => p.Id).OrderBy(id => id).ToListAsync();
            return [.. ids.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        }

        public async Task<int[]> ChildParentIdsAsync(string key)
        {
            await using var scope = _host.Host.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<FamilyContext>();
            var ids = key == "included_parent"
                ? await context.Set<IncludedChild>().AsNoTracking().Select(c => c.ParentId).ToListAsync()
                : await context.Set<AutoChild>().AsNoTracking().Select(c => c.ParentId).ToListAsync();
            return [.. ids];
        }

        public async ValueTask DisposeAsync()
        {
            await _scope.DisposeAsync();
            _host.Dispose();
        }
    }

    /// <summary>A host context with two parents, each with a required dependent that restricts the delete.</summary>
    public sealed class FamilyContext(DbContextOptions<FamilyContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<IncludedParent>(e =>
            {
                e.ToTable("included_parents");
                e.Property(p => p.Id).ValueGeneratedNever();
                e.HasMany(p => p.Children).WithOne().HasForeignKey(c => c.ParentId).IsRequired().OnDelete(DeleteBehavior.Restrict);
            });
            modelBuilder.Entity<IncludedChild>(e =>
            {
                e.ToTable("included_children");
                e.Property(c => c.Id).ValueGeneratedNever();
            });
            modelBuilder.Entity<AutoParent>(e =>
            {
                e.ToTable("auto_parents");
                e.Property(p => p.Id).ValueGeneratedNever();
                e.HasMany(p => p.Children).WithOne().HasForeignKey(c => c.ParentId).IsRequired().OnDelete(DeleteBehavior.Restrict);
                e.Navigation(p => p.Children).AutoInclude();
            });
            modelBuilder.Entity<AutoChild>(e =>
            {
                e.ToTable("auto_children");
                e.Property(c => c.Id).ValueGeneratedNever();
            });
        }
    }

    /// <summary>A parent whose base scope includes its children.</summary>
    public sealed class IncludedParent
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public List<IncludedChild> Children { get; set; } = [];
    }

    /// <summary>A required dependent of <see cref="IncludedParent"/>.</summary>
    public sealed class IncludedChild
    {
        public int Id { get; set; }

        public int ParentId { get; set; }
    }

    /// <summary>A parent whose children are an <c>AutoInclude</c> navigation.</summary>
    public sealed class AutoParent
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public List<AutoChild> Children { get; set; } = [];
    }

    /// <summary>A required dependent of <see cref="AutoParent"/>.</summary>
    public sealed class AutoChild
    {
        public int Id { get; set; }

        public int ParentId { get; set; }
    }
}
