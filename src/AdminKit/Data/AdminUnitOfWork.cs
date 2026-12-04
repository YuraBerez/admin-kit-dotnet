using System.Data.Common;

namespace AdminKit.Data;

/// <summary>
/// One connection and one transaction for every AdminKit context in the async flow of
/// <see cref="ExecuteAsync{T}"/>. Nothing holds a connection between units, so a long Blazor
/// circuit does not keep a pooled connection.
/// </summary>
internal sealed class AdminUnitOfWork(AdminKitDataSource dataSource) : IAdminUnitOfWork
{
    private readonly AsyncLocal<ActiveUnit?> _current = new();

    /// <summary>The unit of the current async flow, or null.</summary>
    internal ActiveUnit? Current => _current.Value;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (_current.Value is not null)
        {
            return await work(cancellationToken).ConfigureAwait(false);
        }

        var connection = await dataSource.DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                _current.Value = new ActiveUnit(connection, transaction);
                try
                {
                    var result = await work(cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return result;
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                finally
                {
                    _current.Value = null;
                }
            }
        }
    }

    /// <summary>The connection and transaction of a running unit.</summary>
    internal sealed record ActiveUnit(DbConnection Connection, DbTransaction Transaction);
}
