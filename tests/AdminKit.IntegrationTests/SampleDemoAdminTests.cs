using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AdminKit.IntegrationTests;

/// <summary>The demo SuperAdmin of the sample: created once, in Development only.</summary>
public sealed class SampleDemoAdminTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_second_start_on_the_same_demo_database_creates_no_second_admin()
    {
        var db = await postgres.CreateDatabaseAsync();
        var settings = DemoSettings(db);

        await using (var first = new DemoHostFactory("Development", settings))
        {
            using var client = first.CreateClient();
        }
        await using (var second = new DemoHostFactory("Development", settings))
        {
            using var client = second.CreateClient();
        }

        Assert.Equal(1L, await AdminCountAsync(db));
    }

    [Fact]
    public async Task Outside_Development_the_demo_admin_is_not_created_even_when_the_setting_is_true()
    {
        var db = await postgres.CreateDatabaseAsync();
        var migrate = await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate");
        Assert.Equal(0, migrate.ExitCode);

        await using (var production = new DemoHostFactory("Production", DemoSettings(db)))
        {
            using var client = production.CreateClient();
        }

        Assert.Equal(0L, await AdminCountAsync(db));
    }

    private static Dictionary<string, string?> DemoSettings(string db) => new()
    {
        ["ConnectionStrings:AdminKit"] = db,
        ["Demo:CreateAdmin"] = "true",
        ["Demo:AdminEmail"] = "demo@example.com",
        ["Demo:AdminPassword"] = "Demo-only-passphrase-2026",
    };

    private static async Task<long> AdminCountAsync(string db) =>
        (long)(await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.admins"))!;

    /// <summary>Starts the sample host in the given environment with its own settings.</summary>
    private sealed class DemoHostFactory(string environment, IReadOnlyDictionary<string, string?> settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        }
    }
}
