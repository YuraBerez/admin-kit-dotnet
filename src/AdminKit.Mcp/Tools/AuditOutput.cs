using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AdminKit.Audit;

namespace AdminKit.Mcp.Tools;

/// <summary>An entry of <c>search_audit</c>: no <c>before</c>, <c>after</c> or IP address.</summary>
internal sealed record McpAuditItem(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("occurred_at")] string OccurredAt,
    [property: JsonPropertyName("actor_kind")] string ActorKind,
    [property: JsonPropertyName("actor_id")] string ActorId,
    [property: JsonPropertyName("actor_name")] string ActorName,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("target_type")] string TargetType,
    [property: JsonPropertyName("target_id")] string? TargetId,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("via")] string? Via)
{
    public static McpAuditItem Of(AdminAuditListItem item) => new(
        item.Id, Time(item.OccurredAt), item.ActorKind, item.ActorId, item.ActorName, item.Action, item.TargetType, item.TargetId, item.State, item.Via);

    /// <summary>UTC, ISO 8601, 7 fraction digits at most.</summary>
    public static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
}

/// <summary>The entry of <c>get_audit_entry</c>: the fields of the audit page detail, without an IP address.</summary>
internal sealed record McpAuditDetail(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("occurred_at")] string OccurredAt,
    [property: JsonPropertyName("actor_kind")] string ActorKind,
    [property: JsonPropertyName("actor_id")] string ActorId,
    [property: JsonPropertyName("actor_name")] string ActorName,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("target_type")] string TargetType,
    [property: JsonPropertyName("target_id")] string? TargetId,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("via")] string? Via,
    [property: JsonPropertyName("module")] string Module,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("correlation_id")] string CorrelationId,
    [property: JsonPropertyName("before")] JsonNode? Before,
    [property: JsonPropertyName("after")] JsonNode? After,
    [property: JsonPropertyName("changed_keys")] IReadOnlyList<string> ChangedKeys,
    [property: JsonPropertyName("attempt_id")] long? AttemptId,
    [property: JsonPropertyName("result_id")] long? ResultId)
{
    public static McpAuditDetail Of(AdminAuditDetail detail)
    {
        var e = detail.Entry;
        return new McpAuditDetail(
            e.Id, McpAuditItem.Time(e.OccurredAt), e.ActorKind, e.ActorId, e.ActorName, e.Action, e.TargetType, e.TargetId, e.State, e.Via,
            detail.Module, detail.Reason, detail.CorrelationId,
            McpAuditJson.Value(detail.Before), McpAuditJson.Value(detail.After),
            [.. detail.ChangedKeys.Where(k => !McpAuditJson.IsIpKey(k))], detail.AttemptId, detail.ResultId);
    }
}

/// <summary>The <c>before</c> and <c>after</c> values of <c>get_audit_entry</c>, and the rule that drops IP-named top-level keys.</summary>
internal static class McpAuditJson
{
    /// <summary>
    /// The stored text as a JSON value (a string when the text is not valid JSON; null when absent). Top-level keys of an
    /// object root whose name has the word <c>ip</c> are dropped, silently (see <see cref="IsIpKey"/>); another root
    /// (array, scalar, string) has no top-level keys, so nothing is dropped from it.
    /// </summary>
    public static JsonNode? Value(string? stored)
    {
        if (stored is null)
        {
            return null;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(stored);
        }
        catch (JsonException)
        {
            return JsonValue.Create(stored);
        }

        if (node is JsonObject root)
        {
            foreach (var key in root.Select(p => p.Key).Where(IsIpKey).ToList())
            {
                root.Remove(key);
            }
        }

        return node;
    }

    /// <summary>
    /// True when the name is <c>ip</c> or splits into words one of which is <c>ip</c>, compared without case. A name splits
    /// at every character that is not a letter or a digit (<c>_</c>, <c>-</c>, space, <c>.</c>) and at camelCase boundaries
    /// (<c>remoteIp</c>, <c>IPAddress</c>). So <c>ip</c>, <c>IP</c>, <c>remote_ip</c>, <c>ip_address</c>, <c>X-Ip</c>,
    /// <c>remoteIp</c> and <c>ipAddress</c> match, and <c>zip</c>, <c>tip</c>, <c>equip</c>, <c>ipsum</c> and <c>description</c> do not.
    /// </summary>
    public static bool IsIpKey(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var start = 0;
        for (var i = 0; i <= name.Length; i++)
        {
            if (i < name.Length && char.IsLetterOrDigit(name[i]) && !Boundary(name, i, start))
            {
                continue;
            }

            if (IsIp(name.AsSpan(start, i - start)))
            {
                return true;
            }

            // A separator is skipped; a camelCase boundary starts the next word at i.
            start = i < name.Length && char.IsLetterOrDigit(name[i]) ? i : i + 1;
        }

        return false;
    }

    private static bool IsIp(ReadOnlySpan<char> word) => word.Equals("ip", StringComparison.OrdinalIgnoreCase);

    private static bool Boundary(string name, int i, int start)
    {
        if (i == start || !char.IsUpper(name[i]))
        {
            return false;
        }

        var previous = name[i - 1];
        return char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && i + 1 < name.Length && char.IsLower(name[i + 1]));
    }
}
