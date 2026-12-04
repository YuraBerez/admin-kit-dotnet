namespace AdminKit;

/// <summary>
/// Runs work in one database connection and one transaction for every AdminKit database context
/// in it, so that a change and its audit entry commit together.
/// </summary>
public interface IAdminUnitOfWork
{
    /// <summary>
    /// Runs <paramref name="work"/> in a transaction. The transaction commits when the work
    /// completes and rolls back when it throws; the exception is not caught. A call inside running
    /// work joins the outer transaction. Do not run work in parallel inside one unit.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="work">The work. It gets the cancellation token.</param>
    /// <param name="cancellationToken">Cancels the work and the commit.</param>
    /// <returns>The result of the work.</returns>
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default);
}
