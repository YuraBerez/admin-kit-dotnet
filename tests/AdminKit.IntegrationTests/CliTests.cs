using System.Diagnostics;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace AdminKit.IntegrationTests;

public sealed class CliTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Public_method_runs_migrate_and_sets_exit_code_0()
    {
        var db = await postgres.CreateDatabaseAsync();
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db));
        Environment.ExitCode = 0;
        try
        {
            Assert.True(await host.RunAdminKitCommandsAsync(["admin-kit", "migrate"]));
            Assert.Equal(0, Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = 0;
        }

        Assert.True(await Sql.TableExistsAsync(db, "admin.settings"));
    }

    [Fact]
    public async Task Other_args_return_false_and_touch_nothing()
    {
        var db = await postgres.CreateDatabaseAsync();
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db));

        Assert.False(await host.RunAdminKitCommandsAsync(["--urls", "x"]));
        Assert.False(await Sql.TableExistsAsync(db, "admin.__migrations_history"));
    }

    [Fact]
    public async Task Grant_to_an_existing_role_gives_data_rights_only()
    {
        var db = await postgres.CreateDatabaseAsync();
        var runtime = await postgres.CreateRoleAsync("runtime");

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", runtime);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(runtime, result.Output, StringComparison.Ordinal);
        var asRuntime = postgres.As(db, runtime);
        await Sql.ScalarAsync(asRuntime, "INSERT INTO admin.settings (key, value, updated_at, updated_by) VALUES ('k', '{}', now(), 'system:cli')");
        Assert.Equal(1L, await Sql.ScalarAsync(asRuntime, "SELECT count(*) FROM admin.settings"));
        var denied = await Assert.ThrowsAsync<PostgresException>(() => Sql.ScalarAsync(asRuntime, "DROP TABLE admin.settings"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        Assert.Equal("f,f,f,f", await Sql.TablePrivilegesAsync(db, runtime, "admin.__migrations_history"));
        Assert.Equal("t,t,t,t", await Sql.TablePrivilegesAsync(db, runtime, "admin.settings"));
    }

    [Fact]
    public async Task Parallel_migrate_with_a_grant_all_succeed()
    {
        var db = await postgres.CreateDatabaseAsync();
        var runtime = await postgres.CreateRoleAsync("runtime");

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            Task.Run(() => AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", runtime))));

        Assert.All(results, r => Assert.True(r.ExitCode == 0, r.Error + r.Output));
        Assert.Equal(Sql.MigrationCount, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.__migrations_history"));
    }

    [Fact]
    public async Task Role_with_capitals_and_a_space_gets_the_rights()
    {
        var db = await postgres.CreateDatabaseAsync();
        var runtime = await postgres.CreateRoleAsync("Runtime Role");

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", runtime);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(0L, await Sql.ScalarAsync(postgres.As(db, runtime), "SELECT count(*) FROM admin.settings"));
    }

    [Fact]
    public async Task Role_name_with_sql_is_one_identifier_and_fails_as_unknown()
    {
        var db = await postgres.CreateDatabaseAsync();

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", "x\"; DROP SCHEMA public CASCADE; --");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("does not exist", result.Error, StringComparison.Ordinal);
        Assert.Equal(1L, await Sql.ScalarAsync(db, "SELECT count(*) FROM pg_namespace WHERE nspname = 'public'"));
        Assert.False(await Sql.TableExistsAsync(db, "admin.settings"));
    }

    [Fact]
    public async Task Grant_to_the_connection_role_is_rejected_and_the_owner_keeps_its_rights()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var db = await postgres.CreateDatabaseAsync(owner);
        var asOwner = postgres.As(db, owner);

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(asOwner), "admin-kit", "migrate", "--grant-to", owner);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("needs no grant", result.Error, StringComparison.Ordinal);
        Assert.False(await Sql.TableExistsAsync(db, "admin.settings"));
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(asOwner), "admin-kit", "migrate")).ExitCode);
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(asOwner), "admin-kit", "migrate")).ExitCode);
        Assert.Equal("t,t,t,t", await Sql.TablePrivilegesAsync(db, owner, "admin.__migrations_history"));
    }

    [Fact]
    public async Task Grant_to_the_schema_owner_from_another_connection_is_rejected()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var db = await postgres.CreateDatabaseAsync(owner);
        await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, owner)), "admin-kit", "migrate");

        // The superuser connection runs this one, so only the ownership check can catch it.
        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", owner);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("t,t,t,t", await Sql.TablePrivilegesAsync(db, owner, "admin.__migrations_history"));
    }

    [Fact]
    public async Task Role_that_does_not_exist_exits_with_1()
    {
        var db = await postgres.CreateDatabaseAsync();

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", "no_such_role");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("does not exist", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("PUBLIC")]
    [InlineData("pg_read_all_data")]
    public async Task Public_and_system_roles_are_rejected_and_get_no_rights(string role)
    {
        var db = await postgres.CreateDatabaseAsync();
        await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate");

        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate", "--grant-to", role);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(false, await Sql.ScalarAsync(db, "SELECT has_table_privilege('public', 'admin.settings', 'SELECT') OR has_schema_privilege('public', 'admin', 'USAGE')"));
        Assert.Equal(false, await Sql.ScalarAsync(db, "SELECT has_table_privilege('pg_read_all_data', 'admin.settings', 'INSERT')"));
    }

    [Fact]
    public async Task Unknown_command_exits_with_2()
    {
        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql("Host=localhost"), "admin-kit", "nope");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Usage:", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Uses_the_migrations_connection_when_it_is_set()
    {
        var owner = await postgres.CreateRoleAsync("owner");
        var runtime = await postgres.CreateRoleAsync("runtime");
        var db = await postgres.CreateDatabaseAsync(owner);

        // The runtime role cannot create schema admin, so only the owner connection can migrate.
        var result = await AdminKitHosts.RunAsync(
            o =>
            {
                o.UsePostgreSql(postgres.As(db, runtime));
                o.MigrationsConnectionString = postgres.As(db, owner);
            },
            "admin-kit", "migrate", "--grant-to", runtime);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(owner, await Sql.ScalarAsync(db, "SELECT tableowner FROM pg_tables WHERE schemaname = 'admin' AND tablename = 'settings'"));
        Assert.Equal(0L, await Sql.ScalarAsync(postgres.As(db, runtime), "SELECT count(*) FROM admin.settings"));
    }

    [Fact]
    public async Task Database_error_exits_with_1()
    {
        var db = await postgres.CreateDatabaseAsync();
        var runtime = await postgres.CreateRoleAsync("runtime");

        // A role without CREATE on the database cannot create schema admin.
        var result = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(postgres.As(db, runtime)), "admin-kit", "migrate");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("failed", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_executable_runs_migrate_out_of_process()
    {
        var db = await postgres.CreateDatabaseAsync();

        var (code, _) = await RunTestHostAsync(db, "admin-kit", "migrate");
        var (unknown, error) = await RunTestHostAsync(db, "admin-kit", "nope");

        Assert.Equal(0, code);
        Assert.True(await Sql.TableExistsAsync(db, "admin.settings"));
        Assert.Equal(2, unknown);
        Assert.Contains("Usage:", error, StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Error)> RunTestHostAsync(string connectionString, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "AdminKit.TestHost.dll"));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["ConnectionStrings__AdminKit"] = connectionString;
        start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        await output;
        return (process.ExitCode, await error);
    }
}
