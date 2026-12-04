using AdminKit;
using Microsoft.AspNetCore.Http.HttpResults;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

string ConnectionString() => builder.Configuration.GetConnectionString("AdminKit")
    ?? throw new InvalidOperationException("The connection string 'AdminKit' is not set.");

builder.Services.AddRazorComponents();
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(ConnectionString()));
builder.Services.AddAdminKit(o => o.UseNpgsql(ConnectionString()));

var app = builder.Build();

// "dotnet AdminKit.Sample.dll admin-kit migrate" applies the AdminKit migrations and exits.
if (await app.RunAdminKitCommandsAsync(args))
{
    return;
}

app.MapAdminKit();

app.MapGet("/", () => new RazorComponentResult<AdminKitVersion>());

// Returns 200 when the PostgreSQL database answers.
app.MapGet("/health", async (NpgsqlDataSource dataSource, CancellationToken cancellationToken) =>
{
    await using var command = dataSource.CreateCommand("SELECT 1");
    await command.ExecuteScalarAsync(cancellationToken);
    return Results.Ok("healthy");
});

await app.RunAsync();

/// <summary>Entry point; public so that integration tests can start the host.</summary>
public partial class Program;
