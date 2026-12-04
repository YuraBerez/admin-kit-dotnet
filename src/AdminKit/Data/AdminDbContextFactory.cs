using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AdminKit.Data;

/// <summary>
/// Creates <see cref="AdminKitDbContext"/> instances. In a unit of work the context uses the unit's
/// connection and transaction; otherwise it uses a pooled connection per operation. The caller
/// disposes the context.
/// </summary>
internal sealed class AdminDbContextFactory(
    AdminKitDataSource dataSource,
    AdminUnitOfWork unitOfWork,
    ILoggerFactory loggerFactory)
{
    public async Task<AdminKitDbContext> CreateAsync(CancellationToken cancellationToken = default)
    {
        if (unitOfWork.Current is { } unit)
        {
            var context = new AdminKitDbContext(AdminKitDbContextOptions.Create(
                b => b.UseNpgsql(unit.Connection, AdminKitDbContextOptions.ConfigureNpgsql), loggerFactory));
            await context.Database.UseTransactionAsync(unit.Transaction, cancellationToken).ConfigureAwait(false);
            return context;
        }

        return new AdminKitDbContext(AdminKitDbContextOptions.Create(
            b => b.UseNpgsql(dataSource.DataSource, AdminKitDbContextOptions.ConfigureNpgsql), loggerFactory));
    }
}
