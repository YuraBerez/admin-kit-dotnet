using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace AdminKit.TestHost;

/// <summary>
/// The host's own migration of the StoreBilling tables (setting <c>AdminKit:Billing</c> = <c>ef</c>):
/// a hosted service that creates them in <c>StartAsync</c>, before the AdminKit table check reads
/// them. <c>AdminKit:BillingTables</c> = <c>false</c> leaves it out (a forgotten migration).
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
