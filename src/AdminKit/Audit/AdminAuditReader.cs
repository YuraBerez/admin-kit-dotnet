using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AdminKit.Authorization;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Audit;

/// <summary>Reads the audit log for the audit page. Every call needs <c>audit.read</c> with an MFA session.</summary>
internal interface IAdminAuditReader
{
    Task<AdminAuditPage> ListAsync(AdminAuditPageRequest request, CancellationToken cancellationToken = default);

    /// <summary>One entry with its attempt or result; null when it does not exist (or the retention deleted it).</summary>
    Task<AdminAuditDetail?> GetAsync(long id, CancellationToken cancellationToken = default);
}

/// <summary>
/// The database implementation of <see cref="IAdminAuditReader"/>. Reads use a context without
/// tracking, outside a unit of work. Paging is a keyset on (<c>occurred_at</c>, <c>id</c>), newest
/// first, with a row value comparison, so a time range page is one range scan of the index
/// <c>(occurred_at, id)</c> (risk R12). Reads are not audited (decision Q6).
/// </summary>
internal sealed class AdminAuditReader(
    IAdminAuthorization authorization,
    AdminDbContextFactory contexts,
    TimeProvider time) : IAdminAuditReader
{
    public const int MaxSize = 100;

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,

        // The page encodes the text; the JSON keeps the stored characters readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task<AdminAuditPage> ListAsync(AdminAuditPageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.Size, MaxSize);
        await authorization.EnsurePermissionAsync(AdminKitPermissions.AuditRead, cancellationToken).ConfigureAwait(false);

        var now = time.GetUtcNow();
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var rows = await PageQuery(context, request, now).Take(request.Size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
            var more = rows.Count > request.Size;
            var items = rows.Take(request.Size).Select(r => r.ToItem(now)).ToList();
            var newer = request.Direction == AdminAuditDirection.Newer;
            if (newer)
            {
                items.Reverse();
            }

            // Older from a cursor: newer entries exist (the page came from them). Newer: older entries exist.
            var hasNewer = newer ? more : request.Cursor is not null;
            var hasOlder = newer || more;
            return new AdminAuditPage(
                items,
                hasNewer && items.Count > 0 ? items[0].Cursor : null,
                hasOlder && items.Count > 0 ? items[^1].Cursor : null);
        }
    }

    public async Task<AdminAuditDetail?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await authorization.EnsurePermissionAsync(AdminKitPermissions.AuditRead, cancellationToken).ConfigureAwait(false);

        var now = time.GetUtcNow();
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var entries = context.AuditEntries.AsNoTracking();
            var row = await entries.Where(e => e.Id == id).Select(e => new
            {
                Entry = e,
                ResultId = entries.Where(r => r.AttemptId == e.Id).OrderBy(r => r.Id).Select(r => (long?)r.Id).FirstOrDefault(),
            }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                return null;
            }

            var e = row.Entry;
            var item = new AdminAuditListItem(
                e.Id, e.OccurredAt, e.ActorKind, e.ActorId, e.ActorName, e.Action, e.TargetType, e.TargetId,
                AdminAuditStates.Of(e.Outcome, row.ResultId is not null, e.OccurredAt, now), e.Ip);
            var before = Parse(e.Before);
            var after = Parse(e.After);
            return new AdminAuditDetail(
                item, e.Module, e.Reason, e.CorrelationId, Format(before, e.Before), Format(after, e.After),
                ChangedKeys(before, after), e.AttemptId, row.ResultId);
        }
    }

    /// <summary>The top-level keys whose values differ between two JSON objects, sorted. Empty when one side is not an object.</summary>
    internal static IReadOnlyList<string> ChangedKeys(JsonNode? before, JsonNode? after)
    {
        if (before is not JsonObject && after is not JsonObject)
        {
            return [];
        }

        var old = before as JsonObject;
        var current = after as JsonObject;
        return [.. (old?.Select(p => p.Key) ?? []).Union(current?.Select(p => p.Key) ?? [], StringComparer.Ordinal)
            .Where(k => !JsonNode.DeepEquals(Value(old, k), Value(current, k)))
            .Order(StringComparer.Ordinal)];
    }

    private static JsonNode? Value(JsonObject? json, string key) => json is not null && json.TryGetPropertyValue(key, out var value) ? value : null;

    private static JsonNode? Parse(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Format(JsonNode? node, string? stored) => node is null ? stored : node.ToJsonString(Indented);

    /// <summary>The page query without the row limit. Internal for the query plan test.</summary>
    internal static IQueryable<Row> PageQuery(AdminKitDbContext context, AdminAuditPageRequest request, DateTimeOffset now)
    {
        var entries = context.AuditEntries.AsNoTracking();
        var query = Filter(entries, entries, request.Filter, now);

        if (request.Cursor is { } cursor)
        {
            var at = cursor.OccurredAt.ToUniversalTime();
            var id = cursor.Id;
            query = request.Direction == AdminAuditDirection.Newer
                ? query.Where(e => EF.Functions.GreaterThan(ValueTuple.Create(e.OccurredAt, e.Id), ValueTuple.Create(at, id)))
                : query.Where(e => EF.Functions.LessThan(ValueTuple.Create(e.OccurredAt, e.Id), ValueTuple.Create(at, id)));
        }

        query = request.Direction == AdminAuditDirection.Newer
            ? query.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
            : query.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id);

        return query.Select(e => new Row(
            e.Id, e.OccurredAt, e.ActorKind, e.ActorId, e.ActorName, e.Action, e.TargetType, e.TargetId, e.Outcome, e.Ip,
            e.Outcome == AdminAuditValues.Attempted && entries.Any(r => r.AttemptId == e.Id)));
    }

    private static IQueryable<AdminAuditEntryRow> Filter(
        IQueryable<AdminAuditEntryRow> query, IQueryable<AdminAuditEntryRow> entries, AdminAuditFilter filter, DateTimeOffset now)
    {
        if (filter.From is { } from)
        {
            var value = from.ToUniversalTime();
            query = query.Where(e => e.OccurredAt >= value);
        }

        if (filter.To is { } to)
        {
            var value = to.ToUniversalTime();
            query = query.Where(e => e.OccurredAt < value);
        }

        if (filter.ActorKind is { } kind)
        {
            query = query.Where(e => e.ActorKind == kind);
        }

        if (filter.ActorId is { } actorId)
        {
            query = query.Where(e => e.ActorId == actorId);
        }

        if (filter.Module is { } module)
        {
            query = query.Where(e => e.Module == module);
        }

        if (filter.Action is { } action)
        {
            query = query.Where(e => e.Action == action);
        }

        if (filter.TargetType is { } targetType)
        {
            query = query.Where(e => e.TargetType == targetType);
        }

        if (filter.TargetId is { } targetId)
        {
            query = query.Where(e => e.TargetId == targetId);
        }

        if (filter.CorrelationId is { } correlationId)
        {
            query = query.Where(e => e.CorrelationId == correlationId);
        }

        // An IPv4 filter also matches the IPv4-mapped IPv6 form (::ffff:a.b.c.d): rows written before the
        // writer mapped them to IPv4 keep that form, and PostgreSQL inet does not treat them as equal.
        var v4 = filter.Ip?.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
        if (filter.Ip is { Prefix: null } ip)
        {
            var address = ip.Address;
            var mapped = v4 ? address.MapToIPv6() : address;
            query = query.Where(e => e.Ip == address || e.Ip == mapped);
        }
        else if (filter.Ip is { Prefix: { } prefix } network)
        {
            var cidr = new System.Net.IPNetwork(network.Address, prefix);
            var mapped = v4 ? new System.Net.IPNetwork(network.Address.MapToIPv6(), prefix + AdminAuditIpFilter.MappedPrefix) : cidr;
            query = query.Where(e => e.Ip != null
                && (EF.Functions.ContainedByOrEqual(e.Ip, cidr) || EF.Functions.ContainedByOrEqual(e.Ip, mapped)));
        }

        switch (filter.Outcome)
        {
            case AdminAuditStates.Succeeded or AdminAuditStates.Failed or AdminAuditStates.Attempted:
                var outcome = filter.Outcome;
                query = query.Where(e => e.Outcome == outcome);
                break;
            case AdminAuditStates.Unknown:
                var cutoff = (now - AdminAuditStates.UnknownAfter).ToUniversalTime();
                query = query.Where(e => e.Outcome == AdminAuditValues.Attempted
                    && e.OccurredAt <= cutoff
                    && !entries.Any(r => r.AttemptId == e.Id));
                break;
            default:
                break;
        }

        return query;
    }

    internal sealed record Row(
        long Id, DateTimeOffset OccurredAt, string ActorKind, string ActorId, string ActorName, string Action,
        string TargetType, string? TargetId, string Outcome, System.Net.IPAddress? Ip, bool HasResult)
    {
        public AdminAuditListItem ToItem(DateTimeOffset now) => new(
            Id, OccurredAt, ActorKind, ActorId, ActorName, Action, TargetType, TargetId,
            AdminAuditStates.Of(Outcome, HasResult, OccurredAt, now), Ip);
    }
}
