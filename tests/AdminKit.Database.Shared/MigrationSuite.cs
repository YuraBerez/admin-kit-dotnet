using AdminKit.Audit;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>The migrations of one provider: apply, apply again, in parallel; the start check.</summary>
public abstract class MigrationSuite(IAdminDatabase database)
{
    [Fact]
    public async Task Migrate_applies_every_migration_and_a_second_run_changes_nothing()
    {
        using var host = await DatabaseHost.CreateAsync(database);

        await host.Get<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);

        await using var context = await host.ContextAsync();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Model_has_no_changes_without_a_migration_and_migrations_are_internal()
    {
        using var host = await DatabaseHost.CreateAsync(database, migrate: false);
        await using var context = await host.ContextAsync();

        Assert.NotEmpty(context.Database.GetMigrations());
        Assert.False(context.Database.HasPendingModelChanges());
        var types = context.Dialect.GetType().Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Migration)) || t.IsSubclassOf(typeof(ModelSnapshot)));
        Assert.All(types, t => Assert.False(t.IsPublic, $"{t.Name} is public"));
    }

    [Fact]
    public async Task Hosts_that_migrate_together_all_succeed()
    {
        using var first = await DatabaseHost.CreateAsync(database, migrate: false);
        using var second = DatabaseHost.Build(database, first.ConnectionString);
        using var third = DatabaseHost.Build(database, first.ConnectionString);

        await Task.WhenAll(
            first.Get<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None),
            second.Services.GetRequiredService<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None),
            third.Services.GetRequiredService<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None));

        await using var context = await first.ContextAsync();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Migration_seeds_the_built_in_roles()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        await using var context = await host.ContextAsync();

        var names = await context.Roles.OrderBy(r => r.NormalizedName).Select(r => r.NormalizedName).ToListAsync();

        Assert.Equal(["ADMIN", "MANAGER", "SUPERADMIN"], names);
    }

    [Fact]
    public async Task Start_check_fails_before_the_migration_and_passes_after_it()
    {
        using var host = await DatabaseHost.CreateAsync(database, migrate: false);
        var check = host.Get<IAdminAuditStartCheck>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => check.CheckAsync(CancellationToken.None));
        Assert.Contains("admin-kit migrate", error.Message, StringComparison.Ordinal);

        await host.Get<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);
        await check.CheckAsync(CancellationToken.None);
    }
}
