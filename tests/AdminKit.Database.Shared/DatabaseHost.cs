using AdminKit.Cli;
using AdminKit.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.Database.Tests;

/// <summary>A migrated database and a host (not started) with AdminKit on one provider.</summary>
internal sealed class DatabaseHost : IDisposable
{
    public const string Password = "correct horse battery staple";

    private DatabaseHost(IHost host, string connectionString)
    {
        Host = host;
        ConnectionString = connectionString;
    }

    public IHost Host { get; }

    public string ConnectionString { get; }

    public static async Task<DatabaseHost> CreateAsync(
        IAdminDatabase database,
        Action<AdminKitOptions>? configure = null,
        bool migrate = true,
        Action<HostApplicationBuilder, AdminKitBuilder>? extend = null,
        string? connectionString = null)
    {
        connectionString ??= await database.CreateDatabaseAsync();
        var host = Build(database, connectionString, configure, extend);
        if (migrate)
        {
            await host.Services.GetRequiredService<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);
        }

        return new DatabaseHost(host, connectionString);
    }

    /// <summary>Builds the host; <paramref name="extend"/> adds more services (for example a module) after AddAdminKit.</summary>
    public static IHost Build(
        IAdminDatabase database,
        string connectionString,
        Action<AdminKitOptions>? configure = null,
        Action<HostApplicationBuilder, AdminKitBuilder>? extend = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        var adminKit = builder.Services.AddAdminKit(o =>
        {
            o.TotpIssuer = "AdminKit Test";
            database.Use(o, connectionString);
            configure?.Invoke(o);
        });
        extend?.Invoke(builder, adminKit);
        return builder.Build();
    }

    public T Get<T>()
        where T : notnull => Host.Services.GetRequiredService<T>();

    /// <summary>Runs <paramref name="work"/> on a context in its own unit of work, which commits at the end.</summary>
    public Task<T> InUnitAsync<T>(Func<AdminKitDbContext, CancellationToken, Task<T>> work) =>
        Get<AdminUnitOfWork>().ExecuteAsync(async ct =>
        {
            await using var context = await Get<AdminDbContextFactory>().CreateAsync(ct);
            return await work(context, ct);
        });

    /// <summary>A context outside a unit of work.</summary>
    public Task<AdminKitDbContext> ContextAsync() => Get<AdminDbContextFactory>().CreateAsync();

    /// <summary>Runs an <c>admin-kit</c> command with the password in the environment.</summary>
    public async Task<(int? ExitCode, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var input = new CliInput(n => n == AdminAccountCommands.SuperAdminPasswordVariable ? Password : null, TextReader.Null, isInputRedirected: true, () => throw new InvalidOperationException("No terminal."));
        var code = await AdminKitCommandRunner.RunAsync(Host.Services, ["admin-kit", .. args], output, error, CancellationToken.None, input);
        return (code, error.ToString());
    }

    /// <summary>Creates an active SuperAdmin with <c>create-superadmin</c> and returns its ID.</summary>
    public async Task<Guid> CreateAdminAsync(string email = "owner@example.com")
    {
        var (code, error) = await RunAsync("create-superadmin", "--email", email);
        Assert.True(code == 0, error);
        await using var context = await ContextAsync();
        var normalized = email.ToUpperInvariant();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            context.Admins.Where(a => a.NormalizedEmail == normalized).Select(a => a.Id));
    }

    public void Dispose() => Host.Dispose();
}
