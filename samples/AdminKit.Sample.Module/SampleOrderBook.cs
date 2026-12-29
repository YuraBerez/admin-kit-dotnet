using System.Collections.Concurrent;

namespace AdminKit.Sample.Orders;

/// <summary>One order of a customer.</summary>
/// <param name="Id">The order number.</param>
/// <param name="CustomerId">The ID of the customer in the customer user store.</param>
/// <param name="Total">The amount.</param>
/// <param name="IsOpen">True until the order is shipped.</param>
public sealed record SampleOrder(int Id, string CustomerId, decimal Total, bool IsOpen);

/// <summary>
/// The data of the sample module: orders and flagged customers, in memory. A real module reads its
/// own tables. Every method that reads or changes data checks the permission itself, because a
/// component can be used on any page (rules 8 and 12 in docs/modules.md).
/// </summary>
public sealed class SampleOrderBook(IAdminAuthorization authorization)
{
    private static readonly IReadOnlyList<SampleOrder> Orders =
    [
        new(1001, "1", 24.90m, false),
        new(1002, "1", 112.00m, true),
        new(1003, "2", 8.50m, true),
        new(1004, "3", 310.25m, false),
        new(1005, "3", 45.00m, true),
        new(1006, "4", 389.00m, false),
        new(1007, "4", 59.00m, false),
        new(1008, "5", 18.50m, true),
        new(1009, "6", 149.00m, true),
        new(1010, "6", 39.90m, false),
        new(1011, "7", 77.40m, true),
        new(1012, "8", 208.00m, false),
        new(1013, "8", 59.00m, true),
        new(1014, "9", 24.00m, false),
        new(1015, "11", 427.90m, true),
        new(1016, "12", 9.50m, true),
    ];

    private static readonly ConcurrentDictionary<string, bool> Flagged = new(StringComparer.Ordinal);

    /// <summary>Lists the orders of one customer.</summary>
    /// <param name="customerId">The customer ID.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The orders, oldest first.</returns>
    public async Task<IReadOnlyList<SampleOrder>> ListAsync(string customerId, CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(SampleModule.ReadPermission, cancellationToken).ConfigureAwait(false);
        return [.. Orders.Where(o => o.CustomerId == customerId)];
    }

    /// <summary>Counts the orders that are not shipped.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of open orders.</returns>
    public async Task<int> CountOpenAsync(CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(SampleModule.ReadPermission, cancellationToken).ConfigureAwait(false);
        return Orders.Count(o => o.IsOpen);
    }

    /// <summary>The new orders for each of the last 14 days, oldest first. Sample numbers.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>14 numbers.</returns>
    public async Task<IReadOnlyList<int>> NewOrdersPerDayAsync(CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(SampleModule.ReadPermission, cancellationToken).ConfigureAwait(false);
        return [2, 3, 1, 4, 3, 2, 2, 3, 4, 2, 5, 6, 4, 3];
    }

    /// <summary>Tells whether a customer is flagged.</summary>
    /// <param name="customerId">The customer ID.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>True when flagged.</returns>
    public async Task<bool> IsFlaggedAsync(string customerId, CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(SampleModule.ReadPermission, cancellationToken).ConfigureAwait(false);
        return Flagged.ContainsKey(customerId);
    }

    /// <summary>Flags a customer for review.</summary>
    /// <param name="customerId">The customer ID.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>False when the customer was already flagged.</returns>
    public async Task<bool> FlagAsync(string customerId, CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(SampleModule.FlagPermission, cancellationToken).ConfigureAwait(false);
        return Flagged.TryAdd(customerId, true);
    }
}
