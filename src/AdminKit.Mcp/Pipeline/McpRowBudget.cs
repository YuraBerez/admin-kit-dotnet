using AdminKit.Entities;

namespace AdminKit.Mcp.Pipeline;

/// <summary>
/// The row budget of each token and entity (ADR-0024, D8): a sliding hour of 60 one-minute buckets (the sum
/// covers 61) and a pending count, in process, for each instance. A key comes only from a resolved,
/// registered entity.
/// </summary>
internal sealed class McpRowBudget(AdminMcpOptions options, TimeProvider time)
{
    /// <summary>The width of one bucket.</summary>
    public static readonly TimeSpan Bucket = TimeSpan.FromMinutes(1);

    /// <summary>The <c>retry_at</c> delay when only the pending rows of other calls block a reservation.</summary>
    public static readonly TimeSpan PendingDelay = TimeSpan.FromSeconds(5);

    /// <summary>The buckets of the window.</summary>
    public const int WindowBuckets = 60;

    private readonly McpSlidingCounter<(Guid TokenId, string Entity)> _rows = new(time, Bucket, WindowBuckets);

    /// <summary>The number of keys.</summary>
    public int Keys => _rows.Count;

    /// <summary>The rows in the window of the key, the pending rows too.</summary>
    public int Used(Guid tokenId, string entity) => _rows.Used((tokenId, entity));

    /// <summary>
    /// Reserves <paramref name="maxRows"/>. An admin with <c>entities.&lt;key&gt;.export</c> (sensitive: an MFA-grade
    /// token in its window) gets a lease with no limit.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>row_budget_exceeded</c> with <c>retry_at</c> and <c>rows_left</c>.</exception>
    public Task<McpRowLease> ReserveAsync(IAdminAuthorization authorization, Guid tokenId, AdminEntity entity, int maxRows, CancellationToken cancellationToken) =>
        ReserveAsync(authorization, tokenId, entity, maxRows, maxRows, cancellationToken);

    /// <summary>
    /// Reserves <c>min(maxRows, rows left)</c> when at least <paramref name="minRows"/> are left (a partial fit, for the
    /// child rows of <c>get_row</c>); <see cref="McpRowLease.MaxRows"/> is the reserved count. An admin with the export
    /// permission gets an unlimited lease of <paramref name="maxRows"/>.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>row_budget_exceeded</c> when fewer than <paramref name="minRows"/> are left.</exception>
    public async Task<McpRowLease> ReserveAsync(IAdminAuthorization authorization, Guid tokenId, AdminEntity entity, int minRows, int maxRows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentOutOfRangeException.ThrowIfLessThan(minRows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, minRows);
        if (await authorization.HasPermissionAsync(entity.Permission(AdminEntityVerbs.Export), cancellationToken).ConfigureAwait(false))
        {
            return new McpRowLease(this, null, maxRows);
        }

        var reservation = _rows.TryReserve((tokenId, entity.Key), options.RowBudgetPerHour, minRows, maxRows, PendingDelay);
        if (!reservation.Ok)
        {
            throw AdminMcpRefusal.RowBudget(time.GetUtcNow() + reservation.RetryAfter, reservation.Left);
        }

        return new McpRowLease(this, reservation.Entry, reservation.Granted);
    }

    /// <summary>Removes the idle keys (the flusher tick).</summary>
    public void Cleanup() => _rows.Cleanup();

    internal void Settle(McpCounterEntry entry, int reserved, int used) => _rows.Settle(entry, reserved, used);
}

/// <summary>One reservation of rows. It settles once: with the rows that the service returned, or with all of them.</summary>
internal sealed class McpRowLease
{
    private readonly McpRowBudget _budget;
    private readonly McpCounterEntry? _entry;
    private int _settled;

    internal McpRowLease(McpRowBudget budget, McpCounterEntry? entry, int maxRows)
    {
        _budget = budget;
        _entry = entry;
        MaxRows = maxRows;
    }

    public int MaxRows { get; }

    /// <summary>True for a lease of an admin with the export permission.</summary>
    public bool Unlimited => _entry is null;

    public bool IsSettled => Volatile.Read(ref _settled) == 1;

    /// <summary>Settles with <paramref name="rows"/>; more than <see cref="MaxRows"/> charges <see cref="MaxRows"/> and throws.</summary>
    /// <returns>False when the lease was already settled.</returns>
    public bool Settle(int rows)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rows);
        if (Interlocked.Exchange(ref _settled, 1) == 1)
        {
            return false;
        }

        var charged = Math.Min(rows, MaxRows);
        if (_entry is not null)
        {
            _budget.Settle(_entry, MaxRows, charged);
        }

        if (rows > MaxRows)
        {
            throw new InvalidOperationException($"AdminKit MCP: the service returned {rows} rows for a reservation of {MaxRows}.");
        }

        return true;
    }
}
