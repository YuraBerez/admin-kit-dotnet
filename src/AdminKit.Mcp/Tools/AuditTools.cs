using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AdminKit.Audit;
using AdminKit.Mcp.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tools;

/// <summary>
/// The audit-log tools <c>search_audit</c> and <c>get_audit_entry</c> (ADR-0024, amendment "audit tools"). Both are
/// <see cref="AdminMcpToolKind.AuditRead"/> tools that read only through <c>IAdminMcpCall.AuditLog</c>: the reader checks
/// <c>audit.read</c> and the MFA window, and the call filter writes the call entry with the returned entry IDs, fail closed.
/// </summary>
internal static class AuditTools
{
    public const string SearchName = "search_audit";
    public const string GetName = "get_audit_entry";
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;

    private static readonly string[] SearchArguments =
        ["from", "to", "actor_kind", "actor_id", "module", "action", "target_type", "target_id", "outcome", "via", "correlation_id", "cursor", "page_size"];

    private static readonly Dictionary<string, int> TextLimits = new(StringComparer.Ordinal)
    {
        ["actor_id"] = 64,
        ["module"] = 128,
        ["action"] = 128,
        ["target_type"] = 128,
        ["target_id"] = 128,
        ["via"] = AdminAuditEntryRow.ViaMaxLength,
        ["correlation_id"] = 64,
        ["cursor"] = McpAuditCursor.MaxLength,
    };

    private static readonly string[] ActorKinds = [AdminAuditValues.ActorAdmin, AdminAuditValues.ActorSystem, AdminAuditValues.ActorAnonymous];

    /// <summary>The registration of <c>search_audit</c>.</summary>
    public static AdminMcpToolRegistration Search() => Limited(AdminMcpToolRegistration.Create(
        SearchAsync,
        SearchName,
        "Searches the audit log of the admin. Needs the audit.read permission and a token inside its two-factor window. "
        + "Returns up to page_size entries, newest first, without the before and after values and without IP addresses (use get_audit_entry for one entry). "
        + "Each call is itself written to the audit log with the IDs of the entries it returned. "
        + "Time window: from is inclusive, to is exclusive, both ISO 8601 with an offset (Z or +hh:mm). Without from, the window starts 7 days before to, or before now when to is also missing. "
        + "The window is at most 31 days (when to is open, from may be at most 31 days old); the default window also applies to the other filters, so pass from to search further back. "
        + "Paging is older only: pass next_cursor as cursor and repeat the same filters. The cursor is opaque and keeps the window of the first page. "
        + "An argument that the input schema cannot check is refused with invalid_argument.",
        AdminMcpToolKind.AuditRead));

    /// <summary>The registration of <c>get_audit_entry</c>.</summary>
    public static AdminMcpToolRegistration Get() => Limited(AdminMcpToolRegistration.Create(
        GetAsync,
        GetName,
        "Returns one audit entry with its stored before and after values, as the audit page shows them, without IP addresses: "
        + "top-level keys of before and after that are named ip (the whole name, or a word of it such as remote_ip or remoteIp) are left out, silently. "
        + "A value that is not JSON is returned as a string. An unknown ID gives null. "
        + "Needs audit.read and a token inside its two-factor window. This tool is not bound by the 31 day window of search_audit.",
        AdminMcpToolKind.AuditRead));

    private static async Task<AdminMcpResult<AdminMcpPage<McpAuditItem>>> SearchAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("Start of the window, inclusive. ISO 8601 with an offset.")] string? from = null,
        [Description("End of the window, exclusive. ISO 8601 with an offset.")] string? to = null,
        [Description("The kind of the actor.")] string? actor_kind = null,
        [Description("The ID of the actor.")] string? actor_id = null,
        [Description("The module of the action, exact.")] string? module = null,
        [Description("The action, exact.")] string? action = null,
        [Description("The type of the target, exact.")] string? target_type = null,
        [Description("The ID of the target, exact.")] string? target_id = null,
        [Description("The outcome of the entry.")] string? outcome = null,
        [Description("The channel of the entry; mcp finds the entries of MCP calls.")] string? via = null,
        [Description("The correlation ID of the request.")] string? correlation_id = null,
        [Description("The next_cursor of the previous page.")] string? cursor = null,
        [Description("The number of entries, 1 to 50. The default is 20.")] int? page_size = null,
        CancellationToken cancellationToken = default)
    {
        var services = request.Services ?? throw new InvalidOperationException("AdminKit MCP: the request has no services.");
        RequireKnownArguments(request, SearchArguments);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["actor_id"] = actor_id,
            ["module"] = module,
            ["action"] = action,
            ["target_type"] = target_type,
            ["target_id"] = target_id,
            ["via"] = via,
            ["correlation_id"] = correlation_id,
            ["cursor"] = cursor,
        };
        foreach (var (name, limit) in TextLimits)
        {
            // The cursor length is a cursor rule: invalid_argument, as every other cursor failure.
            if (name != "cursor" && values[name] is { } text && text.Length > limit)
            {
                throw Invalid(name);
            }
        }

        if (actor_kind is not null && !ActorKinds.Contains(actor_kind, StringComparer.Ordinal))
        {
            throw Invalid("actor_kind");
        }

        if (outcome is not null && !AdminAuditStates.Filters.Contains(outcome, StringComparer.Ordinal))
        {
            throw Invalid("outcome");
        }

        var size = page_size ?? DefaultPageSize;
        if (size is < 1 or > MaxPageSize)
        {
            throw Invalid("page_size");
        }

        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var start = ParseTime(from, "from");
        var end = ParseTime(to, "to");
        AdminAuditCursor? position = null;
        if (cursor is not null)
        {
            var (cursorFrom, cursorPosition) = DecodeCursor(cursor);
            if (start is { } given && given.UtcTicks != cursorFrom.UtcTicks)
            {
                throw Invalid("from");
            }

            start = cursorFrom;
            position = cursorPosition;
        }

        var (effectiveFrom, effectiveTo) = McpAuditWindow.Resolve(start, end, now);
        var filter = new AdminAuditFilter
        {
            From = effectiveFrom,
            To = effectiveTo,
            ActorKind = actor_kind,
            ActorId = actor_id,
            Module = module,
            Action = action,
            TargetType = target_type,
            TargetId = target_id,
            Outcome = outcome,
            CorrelationId = correlation_id,
            Via = via,
        };
        var call = services.GetRequiredService<IAdminMcpCall>();
        var page = await call.AuditLog.ListAsync(new AdminAuditPageRequest(filter, size, position, AdminAuditDirection.Older), cancellationToken).ConfigureAwait(false);
        return AdminMcpResult.Ok(new AdminMcpPage<McpAuditItem>(
            [.. page.Items.Select(McpAuditItem.Of)],
            page.Older is { } older ? McpAuditCursor.Encode(effectiveFrom, older) : null,
            Truncated: false));
    }

    private static async Task<AdminMcpResult<McpAuditDetail?>> GetAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The ID of the entry, 1 or more.")] long id,
        CancellationToken cancellationToken = default)
    {
        var services = request.Services ?? throw new InvalidOperationException("AdminKit MCP: the request has no services.");
        RequireKnownArguments(request, ["id"]);
        var detail = await services.GetRequiredService<IAdminMcpCall>().AuditLog.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return AdminMcpResult.Ok(detail is null ? null : McpAuditDetail.Of(detail));
    }

    /// <summary>The input schema with the limits of the arguments and <c>additionalProperties: false</c>.</summary>
    private static AdminMcpToolRegistration Limited(AdminMcpToolRegistration registration)
    {
        var tool = registration.Tool.ProtocolTool;
        if (JsonNode.Parse(tool.InputSchema.GetRawText()) is not JsonObject schema)
        {
            throw new InvalidOperationException("AdminKit MCP: the input schema of an audit tool is not an object.");
        }

        schema["additionalProperties"] = false;
        if (schema["properties"] is JsonObject properties)
        {
            foreach (var (name, property) in properties)
            {
                if (property is JsonObject limits)
                {
                    Limit(name, limits);
                }
            }
        }

        tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        return registration;
    }

    private static void Limit(string name, JsonObject schema)
    {
        if (TextLimits.TryGetValue(name, out var max))
        {
            schema["maxLength"] = max;
        }

        switch (name)
        {
            case "actor_kind":
                schema["enum"] = new JsonArray([.. ActorKinds.Select(k => (JsonNode)JsonValue.Create(k)!)]);
                break;
            case "outcome":
                schema["enum"] = new JsonArray([.. AdminAuditStates.Filters.Select(k => (JsonNode)JsonValue.Create(k)!)]);
                break;
            case "page_size":
                schema["minimum"] = 1;
                schema["maximum"] = MaxPageSize;
                schema["default"] = DefaultPageSize;
                break;
            case "id":
                schema["minimum"] = 1;
                break;
            default:
                break;
        }
    }

    private static (DateTimeOffset From, AdminAuditCursor Position) DecodeCursor(string cursor)
    {
        try
        {
            return McpAuditCursor.Decode(cursor);
        }
        catch (AdminMcpRefusal)
        {
            throw Invalid("cursor");
        }
    }

    /// <summary>
    /// A date and time with an offset (<c>Z</c> or <c>+hh:mm</c>), or null when the argument is absent. A value without an
    /// offset, or in another shape, is <c>invalid_argument</c>: it is refused, not read as UTC.
    /// </summary>
    private static DateTimeOffset? ParseTime(string? text, string name)
    {
        if (text is null)
        {
            return null;
        }

        return HasOffset(text)
            && DateTimeOffset.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value
            : throw Invalid(name);
    }

    private static bool HasOffset(string text) =>
        text.EndsWith('Z') || (text.Length > 6 && text[^6] is '+' or '-' && text[^3] == ':');

    /// <summary>The SDK does not refuse an argument name that the schema does not have (the schema says <c>additionalProperties: false</c>), so the tool refuses it.</summary>
    private static void RequireKnownArguments(RequestContext<CallToolRequestParams> request, string[] known)
    {
        if (request.Params?.Arguments is { } arguments && arguments.Keys.Any(k => !known.Contains(k, StringComparer.Ordinal)))
        {
            var unknown = arguments.Keys.First(k => !known.Contains(k, StringComparer.Ordinal));
            throw Invalid(unknown.Length <= 64 ? unknown : null);
        }
    }

    /// <summary>An argument that breaks the input schema: <c>invalid_argument</c> with the key, never the value.</summary>
    private static AdminMcpRefusal Invalid(string? name) => new(AdminMcpErrorCodes.InvalidArgument) { Argument = name };
}
