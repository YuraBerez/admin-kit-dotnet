using System.Data.Common;
using Microsoft.Extensions.Logging;

namespace AdminKit.Data;

/// <summary>
/// One connection and one transaction for every AdminKit context in the async flow of
/// <see cref="ExecuteAsync{T}"/>. Nothing holds a connection between units, so a long Blazor
/// circuit does not keep a pooled connection. A unit inside running work joins it, so only the
/// outermost unit commits and runs the after-commit callbacks.
/// </summary>
internal sealed partial class AdminUnitOfWork(AdminKitDataSource dataSource, ILogger<AdminUnitOfWork> logger) : IAdminUnitOfWork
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
                var unit = new ActiveUnit(connection, transaction);
                _current.Value = unit;
                T result;
                try
                {
                    try
                    {
                        result = await work(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        await TryRollbackAsync(transaction).ConfigureAwait(false);
                        throw;
                    }

                    // A failed commit is not followed by a rollback: the server ends the transaction,
                    // and a second error would hide the commit error. Dispose cleans up.
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _current.Value = null;
                }

                // After the real commit, outside the unit: a callback that opens a new unit gets its own.
                unit.RunCommitted(logger);
                return result;
            }
        }
    }

    // The exception of the work is the one the caller must see. A rollback that fails too (for
    // example on a broken connection) must not replace it; dispose closes the connection.
    private static async Task TryRollbackAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // The original exception is rethrown by the caller.
        }
    }

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "An AdminKit after-commit callback failed. The commit stays.")]
    private static partial void LogCallbackFailed(ILogger logger, Exception exception);

    /// <summary>The connection, transaction and after-commit callbacks of a running unit.</summary>
    internal sealed class ActiveUnit(DbConnection connection, DbTransaction transaction)
    {
        private readonly List<Action> _committed = [];
        private readonly Dictionary<object, object> _items = [];

        public DbConnection Connection { get; } = connection;

        public DbTransaction Transaction { get; } = transaction;

        /// <summary>
        /// Runs <paramref name="callback"/> after the outermost unit commits, in the order of the
        /// calls. A rollback drops it. A failed callback is logged; the commit stays.
        /// </summary>
        public void OnCommitted(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            _committed.Add(callback);
        }

        /// <summary>A value that lives as long as the unit, for example a memo of a read.</summary>
        public object GetOrAddItem(object key, Func<object> create)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(create);
            if (!_items.TryGetValue(key, out var value))
            {
                value = create();
                _items[key] = value;
            }

            return value;
        }

        public bool TryGetItem(object key, out object? value)
        {
            var found = _items.TryGetValue(key, out var item);
            value = item;
            return found;
        }

        internal void RunCommitted(ILogger logger)
        {
            foreach (var callback in _committed)
            {
                try
                {
                    callback();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    LogCallbackFailed(logger, ex);
                }
            }

            _committed.Clear();
        }
    }
}
