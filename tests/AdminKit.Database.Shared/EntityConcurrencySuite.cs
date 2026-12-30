using System.Security.Claims;
using AdminKit.Entities;
using AdminKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>
/// The entity write path with a <c>byte[]</c> concurrency token on one provider. SQL Server uses a
/// real <c>rowversion</c> column; the other providers have no such type, so the token is a binary
/// column that the writers change by hand.
/// </summary>
public abstract class EntityConcurrencySuite(IAdminDatabase database)
{
    [Fact]
    public async Task An_update_with_the_loaded_token_succeeds()
    {
        await using var fixture = await CreateAsync();

        var loaded = (await fixture.Entity.FindAsync(fixture.Services, "1", false, CancellationToken.None))!;
        var result = await fixture.Entity.UpdateAsync(fixture.Services, new AdminEntityWrite("1", Values("Mine"), loaded.Version, null), CancellationToken.None);

        Assert.Equal(AdminEntityWriteStatus.Succeeded, result.Status);
        Assert.Equal("Mine", await fixture.NameAsync());
    }

    [Fact]
    public async Task An_update_with_a_stale_token_gives_a_conflict_and_no_write()
    {
        await using var fixture = await CreateAsync();
        var loaded = (await fixture.Entity.FindAsync(fixture.Services, "1", false, CancellationToken.None))!;

        await fixture.ChangeElsewhereAsync();
        var result = await fixture.Entity.UpdateAsync(fixture.Services, new AdminEntityWrite("1", Values("Mine"), loaded.Version, null), CancellationToken.None);
        var reloaded = (await fixture.Entity.FindAsync(fixture.Services, "1", false, CancellationToken.None))!;
        var retry = await fixture.Entity.UpdateAsync(fixture.Services, new AdminEntityWrite("1", Values("Mine"), reloaded.Version, null), CancellationToken.None);

        Assert.Equal(AdminEntityWriteStatus.Conflict, result.Status);
        Assert.Equal(AdminEntityWriteStatus.Succeeded, retry.Status);
        Assert.Equal("Mine", await fixture.NameAsync());
    }

    [Fact]
    public async Task The_entity_service_updates_with_the_version_that_its_find_loaded()
    {
        await using var fixture = await CreateAsync();
        var admin = await fixture.Host.CreateAdminAsync();
        using var scope = fixture.Services.CreateScope();
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, admin.ToString()),
            new Claim(AdminClaims.Amr, AdminClaims.Password),
            new Claim(AdminClaims.Amr, AdminClaims.Mfa),
        };
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        var rows = scope.ServiceProvider.GetRequiredService<IAdminEntityService>();

        var loaded = (await rows.FindAsync(fixture.Entity, "1", AdminSensitiveRead.Never))!;
        var result = await rows.UpdateAsync(fixture.Entity, "1", Values("Mine"), loaded.Version, null);

        Assert.Equal(AdminEntityWriteStatus.Succeeded, result.Status);
        Assert.Equal("Mine", await fixture.NameAsync());
    }

    [Fact]
    public async Task The_MCP_version_text_of_the_loaded_token_decodes_to_the_token_types_and_the_preview_saves_nothing()
    {
        await using var fixture = await CreateAsync();
        var loaded = (await fixture.Entity.FindAsync(fixture.Services, "1", false, CancellationToken.None))!;
        var tokens = fixture.Entity.ConcurrencyTokenTypes(fixture.Services);

        var text = AdminKit.Mcp.Tools.McpVersion.Encode(loaded.Version)!;
        var decoded = AdminKit.Mcp.Tools.EntityWriteTools.Version(tokens, text);
        var preview = await fixture.Entity.PreviewUpdateAsync(fixture.Services, new AdminEntityWrite("1", Values("Preview"), decoded, null), CancellationToken.None);
        var stale = await fixture.Entity.PreviewUpdateAsync(fixture.Services, new AdminEntityWrite("1", Values("Preview"), [new byte[] { 9, 9 }], null), CancellationToken.None);
        Assert.Equal("Original", await fixture.NameAsync());
        var result = await fixture.Entity.UpdateAsync(fixture.Services, new AdminEntityWrite("1", Values("Mine"), decoded, null), CancellationToken.None);

        Assert.NotNull(decoded);
        Assert.Equal(AdminEntityWriteStatus.Succeeded, preview.Status);
        Assert.Equal(AdminEntityWriteStatus.Conflict, stale.Status);
        Assert.Equal(AdminEntityWriteStatus.Succeeded, result.Status);
        Assert.Equal("Mine", await fixture.NameAsync());
    }

    private static Dictionary<string, object?> Values(string name) => new(StringComparer.Ordinal) { ["name"] = name };

    private async Task<Fixture> CreateAsync()
    {
        var connectionString = await database.CreateDatabaseAsync();
        var sqlServer = database.Name == "SQL Server";
        var host = await DatabaseHost.CreateAsync(
            database,
            connectionString: connectionString,
            extend: (builder, adminKit) =>
            {
                builder.Services.AddDbContext<StampContext>(o => database.UseHost(o, connectionString));
                builder.Services.AddSingleton(new StampMode(sqlServer));
                adminKit.AddEntity<StampContext, StampRow>("stamp_row", e =>
                {
                    e.DisplayName = "Rows";
                    e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                    e.Column(r => r.Name);
                    e.Field(r => r.Name);
                });
            });
        await using (var scope = host.Host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<StampContext>();
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            context.Rows.Add(new StampRow { Id = 1, Name = "Original", Stamp = sqlServer ? null! : [1] });
            await context.SaveChangesAsync();
        }

        return new Fixture(host, sqlServer);
    }

    private sealed class Fixture(DatabaseHost host, bool sqlServer) : IAsyncDisposable
    {
        public DatabaseHost Host => host;

        public IServiceProvider Services => host.Host.Services;

        public AdminEntity Entity => host.Get<AdminEntityCatalog>().Find("stamp_row")!;

        public async Task<string> NameAsync()
        {
            await using var scope = Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<StampContext>().Rows.AsNoTracking().SingleAsync()).Name;
        }

        /// <summary>Another writer changes the row: rowversion changes by itself, the binary column by hand.</summary>
        public async Task ChangeElsewhereAsync()
        {
            await using var scope = Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<StampContext>();
            var row = await context.Rows.SingleAsync();
            row.Name = "Changed elsewhere";
            if (!sqlServer)
            {
                row.Stamp = [2];
            }

            await context.SaveChangesAsync();
        }

        public ValueTask DisposeAsync()
        {
            host.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    public sealed record StampMode(bool SqlServer);

    /// <summary>A host context with one table.</summary>
    public sealed class StampContext(DbContextOptions<StampContext> options, StampMode mode) : DbContext(options)
    {
        public DbSet<StampRow> Rows => Set<StampRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<StampRow>().Property(r => r.Id).ValueGeneratedNever();
            var stamp = modelBuilder.Entity<StampRow>().Property(r => r.Stamp);
            if (mode.SqlServer)
            {
                stamp.IsRowVersion();
            }
            else
            {
                stamp.IsConcurrencyToken();
            }
        }
    }

    /// <summary>A row of <see cref="StampContext"/>.</summary>
    public sealed class StampRow
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public byte[] Stamp { get; set; } = [];
    }
}
