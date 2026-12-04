using Npgsql;

namespace AdminKit.TestHost;

/// <summary>
/// The host of the integration tests. Settings: <c>ConnectionStrings:AdminKit</c> (runtime),
/// <c>ConnectionStrings:AdminKitMigrations</c>, <c>AdminKit:ApplyMigrationsOnStart</c>,
/// <c>AdminKit:MigrationsGrantTo</c> and <c>Scenario</c> (<c>plain</c> only for now).
/// </summary>
public sealed class Program
{
    private const string CountSettingsSql = "SELECT count(*) FROM admin.settings";

    private Program()
    {
    }

    /// <summary>Entry point: runs an <c>admin-kit</c> command or the web host.</summary>
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var configuration = builder.Configuration;

        var scenario = configuration["Scenario"] ?? "plain";
        if (scenario != "plain")
        {
            throw new InvalidOperationException($"Unknown scenario '{scenario}'.");
        }

        builder.Services.AddAdminKit(o =>
        {
            if (configuration.GetConnectionString("AdminKit") is { } connectionString)
            {
                o.UseNpgsql(connectionString);
            }

            o.MigrationsConnectionString = configuration.GetConnectionString("AdminKitMigrations");
            o.ApplyMigrationsOnStart = configuration.GetValue<bool>("AdminKit:ApplyMigrationsOnStart");
            o.MigrationsGrantTo = configuration["AdminKit:MigrationsGrantTo"];
        });

        var app = builder.Build();
        if (await app.RunAdminKitCommandsAsync(args))
        {
            return;
        }

        // Reads admin.settings with the runtime connection: shows that the tables exist and that
        // the runtime role may read them.
        app.MapGet("/test/settings-count", async (IConfiguration config, CancellationToken cancellationToken) =>
        {
            await using var connection = new NpgsqlConnection(config.GetConnectionString("AdminKit"));
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(CountSettingsSql, connection);
            return Results.Ok(await command.ExecuteScalarAsync(cancellationToken));
        });

        await app.RunAsync();
    }
}
