using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using AdminKit.Audit;

namespace AdminKit.Mcp.Pipeline;

/// <summary>The audit actions and the target type of the pipeline.</summary>
internal static class McpAuditActions
{
    public const string ToolCall = "adminkit_mcp.tool.call";
    public const string RowReveal = "adminkit_mcp.row.reveal";
    public const string ToolRead = "adminkit_mcp.tool.read";
    public const string ToolDenied = "adminkit_mcp.tool.denied";
    public const string ToolUnknown = "adminkit_mcp.tool.unknown";
    public const string ReadLost = "adminkit_mcp.tool.read_lost";

    /// <summary>The target type of the tool entries; the target ID is the tool name.</summary>
    public const string ToolTarget = "mcp_tool";
}

// The C# names and the JSON names of every after type pass AdminAuditRedactor.IsSecretName: "token_id" would not.

/// <summary>The <c>after</c> of <c>adminkit_mcp.tool.read</c>.</summary>
internal sealed record McpReadAfter(
    [property: JsonPropertyName("tid")] Guid Tid,
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("entity")] string? Entity,
    [property: JsonPropertyName("calls")] int Calls,
    [property: JsonPropertyName("rows")] int Rows,
    [property: JsonPropertyName("row_ids")] IReadOnlyList<string> RowIds,
    [property: JsonPropertyName("ids_truncated")] bool IdsTruncated);

/// <summary>The <c>after</c> of <c>adminkit_mcp.tool.denied</c>: the call-limit (<c>http_429</c>) and write-limit refusals of a minute.</summary>
internal sealed record McpDeniedAfter(
    [property: JsonPropertyName("tid")] Guid Tid,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("http_429")] int Http429,
    [property: JsonPropertyName("tool_errors")] int ToolErrors);

/// <summary>The <c>after</c> of <c>adminkit_mcp.tool.unknown</c>: the calls of a minute with a tool name that the server does not have. The tool is always <c>unknown</c>, never the client's name.</summary>
internal sealed record McpUnknownAfter(
    [property: JsonPropertyName("tid")] Guid? Tid,
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("calls")] int Calls);

/// <summary>The <c>after</c> of <c>adminkit_mcp.tool.read_lost</c>.</summary>
internal sealed record McpLostAfter(
    [property: JsonPropertyName("calls")] int Calls,
    [property: JsonPropertyName("buckets")] int Buckets);

/// <summary>The <c>after</c> of <c>adminkit_mcp.tool.call</c> and <c>adminkit_mcp.row.reveal</c>.</summary>
internal sealed record McpCallAfter(
    [property: JsonPropertyName("tid")] Guid? Tid,
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("entity")] string? Entity = null,
    [property: JsonPropertyName("entry_ids"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<long>? EntryIds = null,
    [property: JsonPropertyName("ids"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Ids = null,
    [property: JsonPropertyName("status"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null,
    [property: JsonPropertyName("preview"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Preview = null);

/// <summary>The key of an aggregate bucket.</summary>
internal readonly record struct McpBucketKey(DateTimeOffset Minute, Guid TokenId, string Action, string? Tool, string? Entity);

/// <summary>One aggregate bucket. Its state changes under its lock; a closed bucket takes no add.</summary>
internal sealed class McpAuditBucket(McpBucketKey key, AdminActor actor, IPAddress? ip, string correlationId)
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<string> _ids = [];

    public McpBucketKey Key { get; } = key;

    public AdminActor Actor { get; } = actor;

    public IPAddress? Ip { get; } = ip;

    public string CorrelationId { get; } = correlationId;

    public bool Closed { get; set; }

    public int Calls { get; private set; }

    public int Rows { get; private set; }

    public int Http429 { get; private set; }

    public int ToolErrors { get; private set; }

    public bool IdsTruncated { get; private set; }

    /// <summary>Ticks in which other buckets were written and this one failed.</summary>
    public int FailedTicks { get; set; }

    public IReadOnlyList<string> Ids => _ids;

    public void AddRead(IReadOnlyCollection<string> rowIds, int extraRows = 0)
    {
        Calls++;
        Rows += rowIds.Count + extraRows;
        foreach (var id in rowIds)
        {
            var cut = McpAuditBuffer.Cut(id);
            if (_seen.Contains(cut))
            {
                continue;
            }

            if (_ids.Count >= McpAuditBuffer.MaxIds)
            {
                IdsTruncated = true;
                continue;
            }

            _seen.Add(cut);
            _ids.Add(cut);
        }
    }

    public void AddDenied(bool http429)
    {
        Calls++;
        if (http429)
        {
            Http429++;
        }
        else
        {
            ToolErrors++;
        }
    }

    public void AddUnknown() => Calls++;

    /// <summary>The audit entry of the bucket.</summary>
    public AdminAuditEntry Entry() => Key.Action == McpAuditActions.ToolUnknown
        ? new AdminAuditEntry(McpAuditActions.ToolUnknown, McpAuditActions.ToolTarget, McpAuditBuffer.UnknownTool, After: new McpUnknownAfter(Key.TokenId == Guid.Empty ? null : Key.TokenId, McpAuditBuffer.UnknownTool, Calls))
        {
            Outcome = AdminAuditOutcome.Failed,
            Reason = AdminMcpErrorCodes.UnknownTool,
        }
        : Key.Action == McpAuditActions.ToolDenied
        ? new AdminAuditEntry(McpAuditActions.ToolDenied, McpAuditActions.ToolTarget, null, After: new McpDeniedAfter(Key.TokenId, AdminMcpErrorCodes.RateLimited, Http429, ToolErrors))
        {
            Outcome = AdminAuditOutcome.Failed,
            Reason = AdminMcpErrorCodes.RateLimited,
        }
        : new AdminAuditEntry(McpAuditActions.ToolRead, McpAuditActions.ToolTarget, Key.Tool, After: McpAuditBuffer.ReadAfter(Key.TokenId, Key.Tool!, Key.Entity, Calls, Rows, _ids, IdsTruncated));
}

/// <summary>
/// The aggregated audit entries of the pipeline (ADR-0024, "Audit"), in memory on each instance: one bucket
/// for each UTC minute, token, action, tool and entity. <see cref="McpAuditFlusher"/> writes the closed buckets.
/// Never an argument value, a search text or a filter value: a bucket gets only row IDs and counts.
/// </summary>
internal sealed class McpAuditBuffer(TimeProvider time)
{
    /// <summary>The fixed tool value of the entry of an unknown tool name (never the client's name).</summary>
    public const string UnknownTool = "unknown";

    /// <summary>The most row IDs of one entry.</summary>
    public const int MaxIds = 500;

    /// <summary>The longest row ID in an entry.</summary>
    public const int MaxIdLength = 200;

    /// <summary>The largest stored <c>after</c> of a read entry, in UTF-8 bytes (under <see cref="AdminAuditRedactor.MaxBytes"/>).</summary>
    public const int MaxAfterBytes = 12 * 1024;

    /// <summary>A closed minute that is not written this long after its end stops the <c>Read</c> calls.</summary>
    public static readonly TimeSpan ReadGate = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<McpBucketKey, McpAuditBucket> _open = new();
    private readonly List<McpAuditBucket> _unwritten = [];
    private readonly Lock _unwrittenLock = new();
    private int _lostCalls;
    private int _lostBuckets;

    /// <summary>True while a closed minute is not written <see cref="ReadGate"/> after its end.</summary>
    public bool Overdue
    {
        get
        {
            var limit = time.GetUtcNow() - ReadGate - TimeSpan.FromMinutes(1);
            if (_open.Keys.Any(k => k.Minute < limit))
            {
                return true;
            }

            lock (_unwrittenLock)
            {
                return _unwritten.Any(b => b.Key.Minute < limit);
            }
        }
    }

    /// <summary>The open and unwritten buckets.</summary>
    public int Count
    {
        get
        {
            lock (_unwrittenLock)
            {
                return _open.Count + _unwritten.Count;
            }
        }
    }

    /// <summary>The calls and buckets that were dropped and not yet reported in a <c>read_lost</c> entry.</summary>
    public (int Calls, int Buckets) Lost
    {
        get
        {
            lock (_unwrittenLock)
            {
                return (_lostCalls, _lostBuckets);
            }
        }
    }

    /// <summary>Adds a <c>Read</c> call with the row IDs that the service returned, and <paramref name="extraRows"/> rows with no ID (child rows), which count in <c>rows</c> only.</summary>
    public void AddRead(Guid tokenId, AdminActor actor, IPAddress? ip, string correlationId, string tool, string? entity, IReadOnlyCollection<string> rowIds, int extraRows = 0) =>
        Add(new McpBucketKey(Minute(), tokenId, McpAuditActions.ToolRead, tool, entity), actor, ip, correlationId, b => b.AddRead(rowIds, extraRows));

    /// <summary>Adds a refusal of the call limit (<paramref name="http429"/>) or of the write limit.</summary>
    public void AddDenied(Guid tokenId, AdminActor actor, IPAddress? ip, string correlationId, bool http429) =>
        Add(new McpBucketKey(Minute(), tokenId, McpAuditActions.ToolDenied, null, null), actor, ip, correlationId, b => b.AddDenied(http429));

    /// <summary>Adds a call of a tool name that the server does not have. The name is not kept.</summary>
    public void AddUnknown(Guid tokenId, AdminActor actor, IPAddress? ip, string correlationId) =>
        Add(new McpBucketKey(Minute(), tokenId, McpAuditActions.ToolUnknown, UnknownTool, null), actor, ip, correlationId, b => b.AddUnknown());

    /// <summary>
    /// Closes the buckets of the minutes before <paramref name="before"/> (a closed bucket is marked under its
    /// lock; a late add makes a new bucket) and returns every unwritten bucket, the oldest first.
    /// </summary>
    public IReadOnlyList<McpAuditBucket> TakeClosed(DateTimeOffset before)
    {
        foreach (var pair in _open)
        {
            if (pair.Key.Minute >= before)
            {
                continue;
            }

            // Marked and removed under the bucket lock: an add that sees Closed finds a new bucket.
            lock (pair.Value)
            {
                pair.Value.Closed = true;
                if (!_open.TryRemove(pair))
                {
                    continue;
                }
            }

            lock (_unwrittenLock)
            {
                _unwritten.Add(pair.Value);
            }
        }

        lock (_unwrittenLock)
        {
            return [.. _unwritten.OrderBy(b => b.Key.Minute)];
        }
    }

    /// <summary>The bucket is in the database.</summary>
    public void Written(McpAuditBucket bucket)
    {
        lock (_unwrittenLock)
        {
            _unwritten.Remove(bucket);
        }
    }

    /// <summary>The bucket is dropped: its calls go to the lost count.</summary>
    public void Drop(McpAuditBucket bucket)
    {
        ArgumentNullException.ThrowIfNull(bucket);
        lock (_unwrittenLock)
        {
            if (_unwritten.Remove(bucket))
            {
                _lostCalls += bucket.Calls;
                _lostBuckets++;
            }
        }
    }

    /// <summary>The <c>read_lost</c> entry was written for <paramref name="calls"/> and <paramref name="buckets"/>.</summary>
    public void LostReported(int calls, int buckets)
    {
        lock (_unwrittenLock)
        {
            _lostCalls -= calls;
            _lostBuckets -= buckets;
        }
    }

    /// <summary>A row ID cut to <see cref="MaxIdLength"/> characters, never inside a surrogate pair.</summary>
    public static string Cut(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (id.Length <= MaxIdLength)
        {
            return id;
        }

        var length = char.IsHighSurrogate(id[MaxIdLength - 1]) ? MaxIdLength - 1 : MaxIdLength;
        return id[..length];
    }

    /// <summary>
    /// The <c>after</c> of a read entry: the row IDs are cut from the end until the stored JSON
    /// (<see cref="AdminAuditRedactor.ToJson"/>, so the escapes count) is at most <see cref="MaxAfterBytes"/>.
    /// </summary>
    public static McpReadAfter ReadAfter(Guid tokenId, string tool, string? entity, int calls, int rows, IReadOnlyList<string> ids, bool truncated)
    {
        var after = new McpReadAfter(tokenId, tool, entity, calls, rows, ids, truncated);
        if (Bytes(after) <= MaxAfterBytes)
        {
            return after;
        }

        // The largest prefix of the IDs that fits.
        int low = 0, high = ids.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (Bytes(after with { RowIds = [.. ids.Take(mid)], IdsTruncated = true }) <= MaxAfterBytes)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return after with { RowIds = [.. ids.Take(low)], IdsTruncated = true };
    }

    /// <summary>The stored size; a value that the redactor replaced by its size (over 16 KB) counts as too large.</summary>
    internal static int Bytes(object after)
    {
        var json = AdminAuditRedactor.ToJson(after, out _) ?? string.Empty;
        return json.StartsWith("{\"_truncated\":true", StringComparison.Ordinal) ? int.MaxValue : Encoding.UTF8.GetByteCount(json);
    }

    private DateTimeOffset Minute()
    {
        var now = time.GetUtcNow().UtcDateTime;
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
    }

    private void Add(McpBucketKey key, AdminActor actor, IPAddress? ip, string correlationId, Action<McpAuditBucket> add)
    {
        while (true)
        {
            var bucket = _open.GetOrAdd(key, k => new McpAuditBucket(k, actor, ip, correlationId));
            lock (bucket)
            {
                if (bucket.Closed)
                {
                    continue;
                }

                add(bucket);
                return;
            }
        }
    }
}
