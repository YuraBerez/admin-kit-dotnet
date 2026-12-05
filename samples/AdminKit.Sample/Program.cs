using AdminKit;
using AdminKit.Sample;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

string ConnectionString() => builder.Configuration.GetConnectionString("AdminKit")
    ?? throw new InvalidOperationException("The connection string 'AdminKit' is not set.");

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(ConnectionString()));
// StoreBilling with the in-memory entitlements store and a small catalog (see SampleBilling.cs).
builder.Services.AddSampleStoreBilling();

builder.Services.AddAdminKit(o =>
{
    o.UseNpgsql(ConnectionString());
    o.TotpIssuer = "AdminKit Sample";
})
    // The billing module: catalog page and dead-letter page. With an app user type, also map it
    // (for example .MapUserType("customer")) to get the "Subscriptions" tab on its detail page.
    .AddStoreBilling(b => b.UseDeadLetters<SampleDeadLetterStore>());

// Outside Development, persist the Data Protection keys (for example PersistKeysToFileSystem on a
// shared volume), or AdminKit stops the start: TOTP secrets and admin cookies need the keys.

var app = builder.Build();

// "dotnet AdminKit.Sample.dll admin-kit migrate" applies the AdminKit migrations and exits.
if (await app.RunAdminKitCommandsAsync(args))
{
    return;
}

app.MapAdminKit();

// The admin shell is under /admin. Until sign-in exists (#4) it redirects to its login page.
app.MapGet("/", () => Results.Redirect("/admin/"));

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
