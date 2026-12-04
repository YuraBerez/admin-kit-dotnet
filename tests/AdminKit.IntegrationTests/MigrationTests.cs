using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AdminKit.IntegrationTests;

public sealed class MigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Empty_database_gets_the_admin_tables_and_its_own_history_table()
    {
        var db = await postgres.CreateDatabaseAsync();

        var result = await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate");

        Assert.Equal(0, result.ExitCode);
        Assert.True(await Sql.TableExistsAsync(db, "admin.__migrations_history"));
        Assert.True(await Sql.TableExistsAsync(db, "admin.settings"));
        Assert.False(await Sql.TableExistsAsync(db, "public.\"__EFMigrationsHistory\""));
        Assert.Equal(
            "key:text,updated_at:timestamp with time zone,updated_by:text,value:jsonb",
            await Sql.ScalarAsync(db, """
                SELECT string_agg(column_name || ':' || data_type, ',' ORDER BY column_name)
                FROM information_schema.columns WHERE table_schema = 'admin' AND table_name = 'settings'
                """));
    }

    [Fact]
    public async Task Second_run_changes_nothing()
    {
        var db = await postgres.CreateDatabaseAsync();
        await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate");

        var result = await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Sql.MigrationCount, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.__migrations_history"));
    }

    [Fact]
    public async Task Host_context_with_the_default_history_table_migrates_in_the_same_database()
    {
        var db = await postgres.CreateDatabaseAsync();
        await AdminKitHosts.RunAsync(o => o.UseNpgsql(db), "admin-kit", "migrate");

        await using (var host = new HostDbContext(new DbContextOptionsBuilder<HostDbContext>().UseNpgsql(db).Options))
        {
            await host.Database.MigrateAsync();
        }

        Assert.True(await Sql.TableExistsAsync(db, "public.orders"));
        Assert.Equal(1L, await Sql.ScalarAsync(db, "SELECT count(*) FROM public.\"__EFMigrationsHistory\""));
        Assert.Equal(Sql.MigrationCount, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.__migrations_history"));
    }
}

/// <summary>A host's own context with the default history table, as a host would have it.</summary>
internal sealed class HostDbContext(DbContextOptions<HostDbContext> options) : DbContext(options);

[DbContext(typeof(HostDbContext))]
[Migration("20260101000000_HostInitial")]
internal sealed class HostInitial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: "orders",
            columns: table => new { id = table.Column<int>(nullable: false) },
            constraints: table => table.PrimaryKey("pk_orders", x => x.id));
}
