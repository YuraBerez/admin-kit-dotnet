using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace AdminKit.TestHost;

/// <summary>
/// The host's own migration of the StoreBilling tables (setting <c>AdminKit:Billing</c> = <c>ef</c>):
/// a hosted service that creates them in <c>StartAsync</c>, before the AdminKit table check reads
/// them. <c>AdminKit:BillingTables</c> = <c>false</c> leaves it out (a forgotten migration);
/// <c>background</c> creates them in a <see cref="BackgroundService"/> instead, after a delay (a migration in
/// <c>ExecuteAsync</c>, which the check at start may run before).
/// </summary>
internal sealed class TestBillingTables(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<TestBillingDbContext>().GetService<IRelationalDatabaseCreator>().CreateTablesAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DuplicateTable)
        {
            // A second host on the same database.
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The same migration in <c>BackgroundService.ExecuteAsync</c>: it finishes after the table check has run.</summary>
internal sealed class TestBillingTablesInBackground(IServiceScopeFactory scopes) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        await new TestBillingTables(scopes).StartAsync(stoppingToken);
    }
}
