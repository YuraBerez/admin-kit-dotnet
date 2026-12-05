using StoreBilling;

namespace AdminKit.StoreBilling;

/// <summary>
/// Reads the dead letters of the host's store notification inbox. Optional: StoreBilling keeps no
/// notifications, so the host owns the inbox and its dead-letter queue. The host implements this
/// interface over its own queue and registers it with
/// <see cref="AdminStoreBillingOptions.UseDeadLetters{TStore}"/> (scoped). The admin only reads
/// it. It must return no raw payload, purchase token, account token or personal data.
/// </summary>
public interface IAdminBillingDeadLetterStore
{
    /// <summary>
    /// Returns one page of dead letters, the newest first. Return at most
    /// <see cref="AdminBillingDeadLetterQuery.PageSize"/> items: AdminKit drops the extra items
    /// and items with an empty or too long <see cref="AdminBillingDeadLetter.Id"/>.
    /// </summary>
    /// <param name="query">The store filter and the page.</param>
    /// <param name="cancellationToken">Cancels the read. AdminKit cancels it after <see cref="AdminStoreBillingOptions.OperationTimeout"/>.</param>
    /// <returns>The page.</returns>
    Task<AdminBillingDeadLetterList> ListAsync(AdminBillingDeadLetterQuery query, CancellationToken cancellationToken);
}

/// <summary>The query of <see cref="IAdminBillingDeadLetterStore.ListAsync"/>.</summary>
public sealed class AdminBillingDeadLetterQuery
{
    /// <summary>The largest page size.</summary>
    public const int MaxPageSize = 100;

    /// <summary>Only the dead letters of this store. Null: all stores.</summary>
    public Store? Store { get; init; }

    /// <summary>The zero-based page index.</summary>
    public int PageIndex { get; init; }

    /// <summary>The page size: 1 to <see cref="MaxPageSize"/>. The default is 25.</summary>
    public int PageSize { get; init; } = 25;
}

/// <summary>One page of dead letters.</summary>
public sealed class AdminBillingDeadLetterList
{
    /// <summary>The dead letters of the page.</summary>
    public required IReadOnlyList<AdminBillingDeadLetter> Items { get; init; }

    /// <summary>The count of all dead letters that match the query, or null when the store does not count. Then the page uses <see cref="HasMore"/>.</summary>
    public long? TotalCount { get; init; }

    /// <summary>True when a next page exists. Used when <see cref="TotalCount"/> is null.</summary>
    public bool HasMore { get; init; }
}

/// <summary>
/// One store notification that the host's worker could not process and moved to its dead-letter
/// queue. It has no payload member on purpose.
/// </summary>
public sealed class AdminBillingDeadLetter
{
    /// <summary>The largest length of <see cref="Id"/>, and the most characters of <see cref="NotificationId"/> that the page shows.</summary>
    public const int MaxIdLength = 200;

    /// <summary>The host's row ID: 1 to 200 characters.</summary>
    public required string Id { get; init; }

    /// <summary>The store that sent the notification.</summary>
    public required Store Store { get; init; }

    /// <summary>The store environment, when the host knows it.</summary>
    public StoreEnvironment? Environment { get; init; }

    /// <summary>The notification ID of the store (<c>StoreNotification.NotificationId</c>), when the host knows it. The page shows the first <see cref="MaxIdLength"/> characters.</summary>
    public string? NotificationId { get; init; }

    /// <summary>The notification kind, when the host parsed it.</summary>
    public NotificationKind? Kind { get; init; }

    /// <summary>When the host received the notification.</summary>
    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary>When the host moved it to the dead-letter queue.</summary>
    public DateTimeOffset? DeadLetteredAt { get; init; }

    /// <summary>The count of processing attempts.</summary>
    public int Attempts { get; init; }

    /// <summary>
    /// A short error text for the admin. The page shows at most 2,000 characters as plain text.
    /// Do not put a payload, a token or personal data in it.
    /// </summary>
    public string? LastError { get; init; }
}
