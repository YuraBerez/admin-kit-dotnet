using System.Net;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.IntegrationTests;

public sealed class StartupTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Migrations_on_start_complete_before_the_first_request()
    {
        var db = await postgres.CreateDatabaseAsync();
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = db,
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/test/settings-count", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Without_the_option_nothing_is_migrated_and_the_missing_audit_table_stops_the_start()
    {
        var db = await postgres.CreateDatabaseAsync();
        await using var factory = new TestHostFactory(new Dictionary<string, string?> { ["ConnectionStrings:AdminKit"] = db });

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient().Dispose());

        Assert.Contains("audit table is missing", ex.Message, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.__migrations_history"));
    }

    [Fact]
    public async Task Two_hosts_that_start_together_migrate_once()
    {
        var db = await postgres.CreateDatabaseAsync();
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = db,
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
        };
        await using var first = new TestHostFactory(settings);
        await using var second = new TestHostFactory(settings);

        await Task.WhenAll(Task.Run(() => first.CreateClient().Dispose()), Task.Run(() => second.CreateClient().Dispose()));

        Assert.Equal(Sql.MigrationCount, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.__migrations_history"));
    }

    [Fact]
    public async Task Hosts_that_start_together_with_a_grant_all_start()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var runtime = await postgres.CreateRoleAsync("runtime");
        var db = await postgres.CreateDatabaseAsync(owner);
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = postgres.As(db, runtime),
            ["ConnectionStrings:AdminKitMigrations"] = postgres.As(db, owner),
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
            ["AdminKit:MigrationsGrantTo"] = runtime,
        };
        var factories = Enumerable.Range(0, 6).Select(_ => new TestHostFactory(settings)).ToList();
        try
        {
            await Task.WhenAll(factories.Select(f => Task.Run(() => f.CreateClient().Dispose())));
        }
        finally
        {
            foreach (var factory in factories)
            {
                await factory.DisposeAsync();
            }
        }

        Assert.Equal(Sql.MigrationCount, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.__migrations_history"));
        Assert.Equal(0L, await Sql.ScalarAsync(postgres.As(db, runtime), "SELECT count(*) FROM admin.settings"));
    }

    [Fact]
    public async Task Migration_role_grants_the_runtime_role_on_start()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var runtime = await postgres.CreateRoleAsync("runtime");
        var db = await postgres.CreateDatabaseAsync(owner);
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = postgres.As(db, runtime),
            ["ConnectionStrings:AdminKitMigrations"] = postgres.As(db, owner),
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
            ["AdminKit:MigrationsGrantTo"] = runtime,
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/test/settings-count", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Sql.ScalarAsync(postgres.As(db, runtime), "INSERT INTO admin.settings (key, value, updated_at, updated_by) VALUES ('k', '{}', now(), 'x')");
        Assert.DoesNotContain(factory.Log.Entries, e => e.Level == LogLevel.Warning && e.Category.StartsWith("AdminKit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Migration_role_without_a_grant_logs_a_warning()
    {
        var db = await postgres.CreateDatabaseAsync();
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = db,
            ["ConnectionStrings:AdminKitMigrations"] = db,
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
        });
        using var client = factory.CreateClient();

        Assert.Contains(factory.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("MigrationsGrantTo", StringComparison.Ordinal));
        Assert.True(await Sql.TableExistsAsync(db, "admin.settings"));
    }

    [Fact]
    public async Task Failed_migration_stops_the_start()
    {
        var db = await postgres.CreateDatabaseAsync();
        var runtime = await postgres.CreateRoleAsync("runtime");
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = postgres.As(db, runtime),
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
        });

        Assert.ThrowsAny<Npgsql.PostgresException>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Grant_to_the_migration_user_stops_the_start_and_keeps_the_owner_rights()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var db = await postgres.CreateDatabaseAsync(owner);
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = postgres.As(db, owner),
            ["ConnectionStrings:AdminKitMigrations"] = postgres.As(db, owner),
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
            ["AdminKit:MigrationsGrantTo"] = owner,
        });

        var ex = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("user of MigrationsConnectionString", ex.Message, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.settings"));
    }

    [Fact]
    public async Task Grant_to_the_schema_owner_on_start_is_rejected()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var db = await postgres.CreateDatabaseAsync(owner);
        await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate");
        await using var factory = new TestHostFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = postgres.As(db, owner),
            ["ConnectionStrings:AdminKitMigrations"] = db,
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
            ["AdminKit:MigrationsGrantTo"] = owner,
        });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("needs no grant", ex.Message, StringComparison.Ordinal);
        Assert.Equal("t,t,t,t", await Sql.TablePrivilegesAsync(db, owner, "admin.__migrations_history"));
    }

    [Theory]
    [MemberData(nameof(InvalidSettings))]
    public void Options_that_are_not_valid_stop_the_start(Dictionary<string, string?> settings, string message)
    {
        using var factory = new TestHostFactory(settings);

        var ex = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    public static TheoryData<Dictionary<string, string?>, string> InvalidSettings() => new()
    {
        { new Dictionary<string, string?>(), "UsePostgreSql" },
        { new Dictionary<string, string?> { ["ConnectionStrings:AdminKit"] = "nonsense" }, "not a valid Npgsql connection string" },
        { new Dictionary<string, string?> { ["ConnectionStrings:AdminKit"] = "Host=localhost", ["ConnectionStrings:AdminKitMigrations"] = "Host=localhost", ["AdminKit:MigrationsGrantTo"] = "public" }, "MigrationsGrantTo" },
        { new Dictionary<string, string?> { ["ConnectionStrings:AdminKit"] = "Host=localhost", ["AdminKit:MigrationsGrantTo"] = "runtime" }, "needs MigrationsConnectionString" },
    };
}
