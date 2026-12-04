using AdminKit;
using Microsoft.AspNetCore.Http.HttpResults;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();
builder.Services.AddSingleton(sp =>
{
    var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("AdminKit")
        ?? throw new InvalidOperationException("The connection string 'AdminKit' is not set.");
    return NpgsqlDataSource.Create(connectionString);
});

var app = builder.Build();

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
