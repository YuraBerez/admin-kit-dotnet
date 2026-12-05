using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoreBilling;

namespace AdminKit.StoreBilling;

/// <summary>
/// One dead letter as the page shows it: <see cref="NotificationId"/> is cut to
/// <see cref="AdminBillingDeadLetter.MaxIdLength"/> characters and <see cref="LastError"/> to
/// <see cref="BillingService.MaxErrorLength"/> characters.
/// </summary>
internal sealed record DeadLetterRow(
    string Id,
    Store Store,
    StoreEnvironment? Environment,
    string? NotificationId,
    NotificationKind? Kind,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? DeadLetteredAt,
    int Attempts,
    string? LastError);

/// <summary>One page of dead letters. <see cref="TotalCount"/> is null when the host store does not count; then <see cref="HasMore"/> is used.</summary>
internal sealed record DeadLetterPage(IReadOnlyList<DeadLetterRow> Items, long? TotalCount, bool HasMore);

/// <summary>The dead-letter read (docs/plans/subscriptions.md, sections 3, 6 and 9).</summary>
internal sealed partial class BillingService
{
    /// <summary>The most characters of <see cref="AdminBillingDeadLetter.LastError"/> that the page shows.</summary>
    public const int MaxErrorLength = 2000;

    /// <summary>
    /// One page of the host's dead letters (<c>billing.read</c>). Null when the host set no
    /// dead-letter store. An item without a valid ID is skipped and the items after
    /// <paramref name="pageSize"/> are dropped, each with a warning.
    /// </summary>
    /// <param name="store">Only this store; null for all stores.</param>
    /// <param name="pageIndex">The zero-based page index.</param>
    /// <param name="pageSize">1 to <see cref="AdminBillingDeadLetterQuery.MaxPageSize"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<DeadLetterPage?> ListDeadLettersAsync(Store? store, int pageIndex, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, AdminBillingDeadLetterQuery.MaxPageSize);
        await access.EnsurePermissionAsync(BillingPermissions.Read, cancellationToken).ConfigureAwait(false);
        if (!services.IsService(typeof(IAdminBillingDeadLetterStore)))
        {
            return null;
        }

        var query = new AdminBillingDeadLetterQuery { Store = store, PageIndex = pageIndex, PageSize = pageSize };
        var list = await CallAsync(
            "dead_letters.read",
            (provider, ct) => provider.GetRequiredService<IAdminBillingDeadLetterStore>().ListAsync(query, ct),
            cancellationToken).ConfigureAwait(false);

        var source = list?.Items ?? [];
        var rows = new List<DeadLetterRow>(Math.Min(source.Count, pageSize));
        var skipped = 0;
        foreach (var item in source)
        {
            if (item is null || string.IsNullOrEmpty(item.Id) || item.Id.Length > AdminBillingDeadLetter.MaxIdLength)
            {
                skipped++;
                continue;
            }

            if (rows.Count == pageSize)
            {
                LogTooManyDeadLetters(logger, source.Count, pageSize);
                break;
            }

            var error = item.LastError is { Length: > MaxErrorLength } text ? text[..MaxErrorLength] : item.LastError;
            var notificationId = item.NotificationId is { Length: > AdminBillingDeadLetter.MaxIdLength } id ? id[..AdminBillingDeadLetter.MaxIdLength] : item.NotificationId;
            rows.Add(new DeadLetterRow(item.Id, item.Store, item.Environment, notificationId, item.Kind, item.ReceivedAt, item.DeadLetteredAt, item.Attempts, error));
        }

        if (skipped > 0)
        {
            LogBadDeadLetters(logger, skipped);
        }

        return new DeadLetterPage(rows, list?.TotalCount is >= 0 ? list.TotalCount : null, list?.HasMore ?? false);
    }

    [LoggerMessage(EventId = 1220, Level = LogLevel.Warning, Message = "The dead-letter store returned {Count} items without a valid ID (1 to 200 characters). They are skipped.")]
    private static partial void LogBadDeadLetters(ILogger logger, int count);

    [LoggerMessage(EventId = 1221, Level = LogLevel.Warning, Message = "The dead-letter store returned {Count} items for a page of {PageSize}. The extra items are dropped.")]
    private static partial void LogTooManyDeadLetters(ILogger logger, int count, int pageSize);
}
