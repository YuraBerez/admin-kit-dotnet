using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AdminKit.Sqlite.IntegrationTests;

/// <summary>The date mapping that a host calls for its own tables, and the upgrade of a database that has text dates.</summary>
public sealed class HostDateTests : IDisposable
{
    /// <summary>The upgrade statement of the Identity guide, for one table and column.</summary>
    private const string UpgradeSql = """
        UPDATE "Members" SET "SeenAt" = CAST(unixepoch("SeenAt") AS INTEGER) * 1000000
          + CASE WHEN instr("SeenAt", '.') > 0
              THEN CAST(substr(substr("SeenAt", instr("SeenAt", '.') + 1, length("SeenAt") - instr("SeenAt", '.') - 6) || '000000', 1, 6) AS INTEGER)
              ELSE 0 END
        WHERE "SeenAt" LIKE '____-__-__ __:__:__%'
        """;

    private const string RebuildSql = """
        CREATE TABLE "Members_new" ("Id" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "SeenAt" INTEGER NULL);
        INSERT INTO "Members_new" SELECT "Id", "Name", "SeenAt" FROM "Members";
        DROP TABLE "Members";
        ALTER TABLE "Members_new" RENAME TO "Members"
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("adminkit-hostdates-").FullName;

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = Path.Combine(_folder, "host.db") }.ToString();

    [Fact]
    public async Task Mapped_dates_are_integers_that_compare_and_sort()
    {
        await using (var context = new MappedContext(ConnectionString))
        {
            await context.Database.EnsureCreatedAsync();
            context.Members.AddRange(
                new Member { Id = 1, SeenAt = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.FromHours(2)) },
                new Member { Id = 2, SeenAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) },
                new Member { Id = 3, SeenAt = null });
            await context.SaveChangesAsync();
        }

        await using var read = new MappedContext(ConnectionString);
        var order = await read.Members.Where(m => m.SeenAt != null).OrderBy(m => m.SeenAt).Select(m => m.Id).ToListAsync();
        var recent = await read.Members.CountAsync(m => m.SeenAt > new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal([2, 1], order);
        Assert.Equal(1, recent);
        Assert.Equal("integer", await ScalarAsync("SELECT typeof(\"SeenAt\") FROM \"Members\" WHERE \"Id\" = 1"));
        Assert.Equal("null", await ScalarAsync("SELECT typeof(\"SeenAt\") FROM \"Members\" WHERE \"Id\" = 3"));
    }

    [Fact]
    public async Task Mapping_needs_no_migration_for_a_new_database_and_does_not_touch_other_types()
    {
        await using var context = new MappedContext(ConnectionString);
        await context.Database.EnsureCreatedAsync();

        Assert.Equal("INTEGER", await ScalarAsync("SELECT type FROM pragma_table_info('Members') WHERE name = 'SeenAt'"));
        Assert.Equal("TEXT", await ScalarAsync("SELECT type FROM pragma_table_info('Members') WHERE name = 'Name'"));
    }

    [Fact]
    public async Task Upgrade_statement_converts_text_dates_so_the_mapped_context_reads_them()
    {
        var withFraction = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.FromHours(2)).AddTicks(1234567);
        var withShortFraction = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(-5)).AddTicks(5_000_000);
        var whole = new DateTimeOffset(2025, 6, 1, 8, 30, 0, TimeSpan.Zero);
        await using (var old = new PlainContext(ConnectionString))
        {
            await old.Database.EnsureCreatedAsync();
            old.Members.AddRange(
                new Member { Id = 1, SeenAt = withFraction },
                new Member { Id = 2, SeenAt = withShortFraction },
                new Member { Id = 3, SeenAt = whole },
                new Member { Id = 4, SeenAt = null });
            await old.SaveChangesAsync();
        }

        await ExecuteAsync(UpgradeSql);
        await ExecuteAsync(UpgradeSql); // runs twice without harm: only ISO text values change

        // The column keeps its TEXT type until the migration rebuilds the table, as the EF Core
        // AlterColumn operation does: the rebuild copies the values into an INTEGER column.
        await ExecuteAsync(RebuildSql);

        await using var read = new MappedContext(ConnectionString);
        var rows = await read.Members.OrderBy(m => m.Id).ToListAsync();
        Assert.Equal(withFraction.UtcDateTime.AddTicks(-withFraction.UtcDateTime.Ticks % 10), rows[0].SeenAt!.Value.UtcDateTime);
        Assert.Equal(withShortFraction.UtcDateTime, rows[1].SeenAt!.Value.UtcDateTime);
        Assert.Equal(whole, rows[2].SeenAt);
        Assert.Equal([2, 1], await read.Members.Where(m => m.SeenAt > new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero)).OrderBy(m => m.SeenAt).Select(m => m.Id).ToListAsync());
        Assert.Null(rows[3].SeenAt);
    }

    [Fact]
    public async Task Explicit_HasConversion_keeps_its_own_converter_next_to_the_convention()
    {
        var at = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.FromHours(2));
        var converter = new DateTimeOffsetToBinaryConverter();
        long expected = converter.ConvertToProviderExpression.Compile()(at);

        await using (var context = new ExplicitConverterContext(ConnectionString))
        {
            await context.Database.EnsureCreatedAsync();
            context.Members.Add(new Member { Id = 1, SeenAt = at });
            await context.SaveChangesAsync();
        }

        Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), await ScalarAsync("SELECT \"SeenAt\" FROM \"Members\" WHERE \"Id\" = 1"));

        await using var read = new ExplicitConverterContext(ConnectionString);
        Assert.Equal(at, (await read.Members.SingleAsync()).SeenAt);
    }

    [Fact]
    public async Task Owned_DateTimeOffset_gets_the_convention()
    {
        var at = new DateTimeOffset(2026, 2, 1, 9, 30, 0, TimeSpan.FromHours(1));
        await using (var context = new OwnedContext(ConnectionString))
        {
            await context.Database.EnsureCreatedAsync();
            context.Accounts.AddRange(
                new Account { Id = 1, LastVisit = new Visit { At = at } },
                new Account { Id = 2, LastVisit = new Visit { At = at.AddDays(-30) } });
            await context.SaveChangesAsync();
        }

        Assert.Equal("integer", await ScalarAsync("SELECT typeof(\"LastVisit_At\") FROM \"Accounts\" WHERE \"Id\" = 1"));

        await using var read = new OwnedContext(ConnectionString);
        var accounts = await read.Accounts.OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(at, accounts[0].LastVisit!.At);
        Assert.Equal([2, 1], await read.Accounts.OrderBy(a => a.LastVisit!.At).Select(a => a.Id).ToListAsync());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class Member
    {
        public int Id { get; set; }

        public string Name { get; set; } = "member";

        public DateTimeOffset? SeenAt { get; set; }
    }

    // Two context types: EF Core caches one model for each context type.
    private abstract class HostContext(string connectionString) : DbContext
    {
        public DbSet<Member> Members => Set<Member>();

        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(connectionString);
    }

    private sealed class MappedContext(string connectionString) : HostContext(connectionString)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) => builder.UseAdminKitSqliteDateTimes();
    }

    private sealed class PlainContext(string connectionString) : HostContext(connectionString);

    private sealed class ExplicitConverterContext(string connectionString) : HostContext(connectionString)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) => builder.UseAdminKitSqliteDateTimes();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Member>().Property(m => m.SeenAt).HasConversion(new DateTimeOffsetToBinaryConverter());
    }

    private sealed class Account
    {
        public int Id { get; set; }

        public Visit? LastVisit { get; set; }
    }

    private sealed class Visit
    {
        public DateTimeOffset At { get; set; }
    }

    private sealed class OwnedContext(string connectionString) : DbContext
    {
        public DbSet<Account> Accounts => Set<Account>();

        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(connectionString);

        protected override void ConfigureConventions(ModelConfigurationBuilder builder) => builder.UseAdminKitSqliteDateTimes();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Account>().OwnsOne(a => a.LastVisit);
    }
}
