using System.Globalization;
using System.Net;

namespace AdminKit.Audit;

/// <summary>The display states of an entry: the stored outcomes, and two computed states of an attempt without a result.</summary>
internal static class AdminAuditStates
{
    public const string Succeeded = AdminAuditValues.Succeeded;
    public const string Failed = AdminAuditValues.Failed;

    /// <summary>An attempt that has its result entry.</summary>
    public const string Attempted = AdminAuditValues.Attempted;

    /// <summary>An attempt without a result entry, younger than <see cref="UnknownAfter"/>.</summary>
    public const string Pending = "pending";

    /// <summary>An attempt without a result entry, older than <see cref="UnknownAfter"/>: the call may or may not have happened.</summary>
    public const string Unknown = "unknown";

    /// <summary>The age after which an attempt without a result is unknown (plan, section 2).</summary>
    public static readonly TimeSpan UnknownAfter = TimeSpan.FromMinutes(5);

    /// <summary>The outcome filter values, in the order of the filter list.</summary>
    public static IReadOnlyList<string> Filters { get; } = [Succeeded, Failed, Attempted, Unknown];

    /// <summary>The state of an entry: its outcome, or for an attempt without a result pending or unknown by age.</summary>
    public static string Of(string outcome, bool hasResult, DateTimeOffset occurredAt, DateTimeOffset now) =>
        !string.Equals(outcome, Attempted, StringComparison.Ordinal) || hasResult ? outcome
        : occurredAt <= now - UnknownAfter ? Unknown
        : Pending;
}

/// <summary>The position of a page edge: the time and ID of an entry. The page order is (time, ID), newest first.</summary>
/// <param name="OccurredAt">The database time of the entry.</param>
/// <param name="Id">The ID of the entry.</param>
internal sealed record AdminAuditCursor(DateTimeOffset OccurredAt, long Id)
{
    /// <summary>The query string form: UTC ticks and the ID, joined by <c>_</c>.</summary>
    public string Format() => string.Create(CultureInfo.InvariantCulture, $"{OccurredAt.UtcTicks}_{Id}");

    public static AdminAuditCursor? Parse(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var parts = text.Split('_');
        return parts.Length == 2
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? new AdminAuditCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id)
            : null;
    }
}

/// <summary>An IP filter: one address, or a network when <see cref="Prefix"/> is set.</summary>
/// <param name="Address">The address, or the network address.</param>
/// <param name="Prefix">The prefix length of a network; null for one address.</param>
internal sealed record AdminAuditIpFilter(IPAddress Address, int? Prefix)
{
    /// <summary>The prefix length of <c>::ffff:0:0/96</c>, the IPv4-mapped IPv6 range.</summary>
    public const int MappedPrefix = 96;

    /// <summary>Parses <c>203.0.113.7</c> or <c>203.0.113.0/24</c> (also IPv6). Null when the text is not valid.</summary>
    public static AdminAuditIpFilter? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();

        // IPAddress also reads short IPv4 forms ("203.0.113" is 203.0.0.113); only the full form is accepted.
        if (text.Contains('.', StringComparison.Ordinal) && !text.Contains(':', StringComparison.Ordinal) && text.Split('/')[0].Count(c => c == '.') != 3)
        {
            return null;
        }

        if (IPAddress.TryParse(text, out var address) && !text.Contains('/', StringComparison.Ordinal))
        {
            return new AdminAuditIpFilter(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, null);
        }

        // A network with bits after the prefix (10.0.0.1/8) is refused: PostgreSQL cidr rejects it.
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        return slash > 0
            && IPNetwork.TryParse(text, out var network)
            && IPAddress.TryParse(text.AsSpan(0, slash), out var given)
            && network.BaseAddress.Equals(given)
            ? network.BaseAddress.IsIPv4MappedToIPv6 && network.PrefixLength >= MappedPrefix
                ? new AdminAuditIpFilter(network.BaseAddress.MapToIPv4(), network.PrefixLength - MappedPrefix)
                : new AdminAuditIpFilter(network.BaseAddress, network.PrefixLength)
            : null;
    }
}

/// <summary>
/// The filters of the audit page. Every filter is optional and exact; they combine with <c>AND</c>.
/// The page keeps them in the query string.
/// </summary>
internal sealed record AdminAuditFilter
{
    public DateTimeOffset? From { get; init; }

    /// <summary>The exclusive end: entries before this time. The page passes the end of the unit that the admin typed.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary><c>admin</c>, <c>system</c> or <c>anonymous</c>.</summary>
    public string? ActorKind { get; init; }

    public string? ActorId { get; init; }

    public string? Module { get; init; }

    public string? Action { get; init; }

    public string? TargetType { get; init; }

    public string? TargetId { get; init; }

    /// <summary>One of <see cref="AdminAuditStates.Filters"/>.</summary>
    public string? Outcome { get; init; }

    public string? CorrelationId { get; init; }

    public AdminAuditIpFilter? Ip { get; init; }

    /// <summary>The channel of the entry, exact (<see cref="AdminAuditValues.ViaMcp"/>).</summary>
    public string? Via { get; init; }
}

/// <summary>The direction of a page from its cursor.</summary>
internal enum AdminAuditDirection
{
    /// <summary>Entries before the cursor (the first page when there is no cursor).</summary>
    Older,

    /// <summary>Entries after the cursor.</summary>
    Newer,
}

/// <summary>A page request.</summary>
/// <param name="Filter">The filters.</param>
/// <param name="Size">The number of rows: 25, 50 or 100 on the page.</param>
/// <param name="Cursor">The edge to page from; null for the newest page.</param>
/// <param name="Direction">Older or newer than <paramref name="Cursor"/>.</param>
internal sealed record AdminAuditPageRequest(AdminAuditFilter Filter, int Size, AdminAuditCursor? Cursor = null, AdminAuditDirection Direction = AdminAuditDirection.Older);

/// <summary>A row of the list.</summary>
internal sealed record AdminAuditListItem(
    long Id,
    DateTimeOffset OccurredAt,
    string ActorKind,
    string ActorId,
    string ActorName,
    string Action,
    string TargetType,
    string? TargetId,
    string State,
    IPAddress? Ip,
    string? Via = null)
{
    public AdminAuditCursor Cursor => new(OccurredAt, Id);
}

/// <summary>A page of entries, newest first.</summary>
/// <param name="Items">The rows.</param>
/// <param name="Newer">The cursor of the "Newer" link; null when there is no newer entry.</param>
/// <param name="Older">The cursor of the "Older" link; null when there is no older entry.</param>
internal sealed record AdminAuditPage(IReadOnlyList<AdminAuditListItem> Items, AdminAuditCursor? Newer, AdminAuditCursor? Older);

/// <summary>One entry with its detail. <see cref="Before"/> and <see cref="After"/> are the stored (redacted) JSON, indented.</summary>
internal sealed record AdminAuditDetail(
    AdminAuditListItem Entry,
    string Module,
    string? Reason,
    string CorrelationId,
    string? Before,
    string? After,
    IReadOnlyList<string> ChangedKeys,
    long? AttemptId,
    long? ResultId);
