using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tools;

/// <summary>
/// The entity write tools (ADR-0024, amendment "entity write tools"): <c>create_row</c>, <c>update_row</c> and
/// <c>run_row_action</c>. Each tool reads its arguments with a strict reader, checks the entity, its read permission,
/// the opt-in and the permission of the verb (database path) before any value, then the MCP-writable fields, the values
/// and the foreign key scopes. It writes only through <see cref="IAdminMcpCall.Writes"/>: the entity service of the form
/// or the action runner. <c>confirm = false</c> is a preview that saves nothing. A result has statuses and codes only,
/// never a value, a host message or the text of an exception.
/// </summary>
internal static class EntityWriteTools
{
    public const string CreateName = "create_row";
    public const string UpdateName = "update_row";
    public const string ActionName = "run_row_action";

    /// <summary>The most keys of <c>values</c> or <c>changes</c>.</summary>
    public const int MaxValues = 50;

    /// <summary>The most IDs of one <c>run_row_action</c> call (a built-in delete and a restore take 1).</summary>
    public const int MaxIds = 20;

    /// <summary>The longest reason (the limit of the runner and the audit).</summary>
    public const int MaxReason = AdminEntityService.MaxReasonLength;

    public const string Preview = "preview";
    public const string Succeeded = "succeeded";
    public const string Invalid = "invalid";
    public const string NotFound = "not_found";
    public const string Conflict = "conflict";
    public const string InUse = "in_use";
    public const string Duplicate = "duplicate";
    public const string Rejected = "rejected";

    /// <summary>The error key of an error of the row (or of a field that <c>describe_entity</c> does not show).</summary>
    public const string RowKey = "row";

    public static readonly IReadOnlyList<string> CreateKeys = ["entity", "values", "reason", "confirm"];

    public static readonly IReadOnlyList<string> UpdateKeys = ["entity", "id", "changes", "version", "reason", "confirm"];

    public static readonly IReadOnlyList<string> ActionKeys = ["entity", "action", "ids", "reason", "confirm"];

    private const string Values = """
        { "type": "object", "minProperties": 1, "maxProperties": 50,
          "propertyNames": { "pattern": "^[a-z][a-z0-9_]{0,49}$" },
          "additionalProperties": { "type": ["string", "number", "boolean", "null"] } }
        """;

    private const string Common = """
        "entity": { "type": "string", "pattern": "^[a-z][a-z0-9_]{0,39}$", "maxLength": 40 },
        "reason": { "type": "string", "minLength": 1, "maxLength": 1000 },
        "confirm": { "type": "boolean" }
        """;

    public const string CreateSchema = """
        { "type": "object", "additionalProperties": false, "required": ["entity", "values", "reason", "confirm"],
          "properties": {
        """ + Common + """
        , "values":
        """ + Values + " } }";

    public const string UpdateSchema = """
        { "type": "object", "additionalProperties": false, "required": ["entity", "id", "changes", "version", "reason", "confirm"],
          "properties": {
        """ + Common + """
        , "id": { "type": "string", "minLength": 1, "maxLength": 200 },
          "version": { "type": "string", "minLength": 1, "maxLength": 4096 },
          "changes":
        """ + Values + " } }";

    public const string ActionSchema = """
        { "type": "object", "additionalProperties": false, "required": ["entity", "action", "ids", "reason", "confirm"],
          "properties": {
        """ + Common + """
        , "action": { "type": "string", "minLength": 1, "maxLength": 200 },
          "ids": { "type": "array", "minItems": 1, "maxItems": 20, "uniqueItems": true,
            "items": { "type": "string", "minLength": 1, "maxLength": 200 } } } }
        """;

    private const string ConfirmNote =
        " With confirm = false nothing is saved and the result shows what the call would do; with confirm = true the change is saved."
        + " confirm is not an approval by a person: ask the user before a call with confirm = true."
        + " Each call, a preview too, counts against the write limit of the token. The reason goes into the audit log.";

    public static AdminMcpToolRegistration CreateRow() => AdminMcpToolRegistration.Create(
        CreateAsync,
        CreateName,
        "Creates one row of an entity, through the same checks as the admin form. Use the fields that describe_entity marks writable_on_create; a value is a JSON scalar of the field kind, or null."
        + " A foreign key value must be a row of target_entity that the admin can see."
        + ConfirmNote
        + " A create is not idempotent: after service_error, do not call create_row again. Search with search_rows first and ask the user.",
        AdminMcpToolKind.Write,
        isListed: (c, ct) => AnyEntityAsync(c, o => o.CanCreate, AdminEntityVerbs.Create, ct),
        configure: o =>
        {
            o.Destructive = false;
            o.Idempotent = false;
        },
        inputSchema: CreateSchema);

    public static AdminMcpToolRegistration UpdateRow() => AdminMcpToolRegistration.Create(
        UpdateAsync,
        UpdateName,
        "Changes fields of one row of an entity, through the same checks as the admin form. Use the fields that describe_entity marks writable_on_update, and the version from get_row."
        + ConfirmNote
        + " A conflict means that the row changed after get_row: do not repeat the call. Read the row again with get_row and ask the user.",
        AdminMcpToolKind.Write,
        isListed: (c, ct) => AnyEntityAsync(c, o => o.CanUpdate, AdminEntityVerbs.Update, ct),
        configure: o =>
        {
            o.Destructive = true;
            o.Idempotent = false;
        },
        inputSchema: UpdateSchema);

    public static AdminMcpToolRegistration RunRowAction() => AdminMcpToolRegistration.Create(
        ActionAsync,
        ActionName,
        "Runs one action of an entity on rows, through the same checks as the admin action bar. Use an action id from describe_entity. The built-in delete and restore take exactly 1 id; a row action takes 1 id; a bulk action takes 1 to 20 ids."
        + ConfirmNote
        + " A delete cannot be undone.",
        AdminMcpToolKind.Write,
        isListed: AnyActionAsync,
        configure: o =>
        {
            o.Destructive = true;
            o.Idempotent = false;
        },
        inputSchema: ActionSchema);

    private static IServiceProvider Services(RequestContext<CallToolRequestParams> request) =>
        request.Services ?? throw new InvalidOperationException("AdminKit MCP: the request has no services.");

    private static async ValueTask<bool> AnyEntityAsync(AdminMcpListContext context, Func<AdminMcpEntityOptions, bool> optIn, string verb, CancellationToken cancellationToken)
    {
        foreach (var (key, opts) in context.Options.Entities.Where(e => optIn(e.Value) && !context.Options.Excluded.Contains(e.Key)))
        {
            if (await context.MayUseAsync($"{AdminEntityCatalog.ModuleId}.{key}.{verb}", cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    private static async ValueTask<bool> AnyActionAsync(AdminMcpListContext context, CancellationToken cancellationToken)
    {
        foreach (var (key, opts) in context.Options.Entities.Where(e => !context.Options.Excluded.Contains(e.Key)))
        {
            foreach (var id in opts.Actions)
            {
                var builtIn = string.Equals(id, $"{AdminEntityCatalog.ModuleId}.{key}.{AdminEntityVerbs.Delete}", StringComparison.Ordinal)
                    || string.Equals(id, $"{AdminEntityCatalog.ModuleId}.{key}.{AdminEntityVerbs.Restore}", StringComparison.Ordinal);
                var permission = builtIn ? $"{AdminEntityCatalog.ModuleId}.{key}.{AdminEntityVerbs.Delete}" : context.Modules?.FindAction(id)?.Action.Permission;
                if (permission is not null && await context.MayUseAsync(permission, cancellationToken).ConfigureAwait(false))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static async Task<AdminMcpResult<JsonObject>> CreateAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        // The shape first, then the entity, its read permission, the opt-in and the verb, then the values.
        var args = McpArguments.Read(request.Params?.Arguments, CreateKeys);
        var key = args.EntityKey();
        var raw = ReadValues(args, "values");
        var reason = Reason(args);
        var confirm = Confirm(args);

        var services = Services(request);
        var access = services.GetRequiredService<EntityAccess>();
        var entity = await access.ReadableAsync(key, cancellationToken).ConfigureAwait(false);
        if (access.OptionsOf(entity) is not { CanCreate: true } || !entity.Has(AdminEntityOperations.Create))
        {
            throw new AdminMcpRefusal(AdminMcpErrorCodes.ToolUnavailable);
        }

        await access.EnsureOnDatabaseAsync(entity.Permission(AdminEntityVerbs.Create), cancellationToken).ConfigureAwait(false);
        var writes = services.GetRequiredService<IAdminMcpCall>().Writes;
        var (values, referenceErrors) = await TypedAsync(entity, access.View(entity), writes, raw, "values", create: true, cancellationToken).ConfigureAwait(false);
        if (referenceErrors.Count > 0)
        {
            return Done(writes, entity, null, Invalid, values.Keys, ErrorsOf(entity, referenceErrors), preview: !confirm);
        }

        var result = confirm
            ? await writes.CreateAsync(entity, values, reason, cancellationToken).ConfigureAwait(false)
            : await writes.PreviewCreateAsync(entity, values, reason, cancellationToken).ConfigureAwait(false);
        return Done(writes, entity, result.Succeeded ? result.Id : null, StatusOf(result, confirm), values.Keys, Errors(entity, result), preview: !confirm);
    }

    private static async Task<AdminMcpResult<JsonObject>> UpdateAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        var args = McpArguments.Read(request.Params?.Arguments, UpdateKeys);
        var key = args.EntityKey();
        var id = args.String("id", required: true)!;
        var raw = ReadValues(args, "changes");
        var version = args.String("version", required: true, max: McpVersion.MaxLength)!;
        var reason = Reason(args);
        var confirm = Confirm(args);

        var services = Services(request);
        var access = services.GetRequiredService<EntityAccess>();
        var entity = await access.ReadableAsync(key, cancellationToken).ConfigureAwait(false);
        if (access.OptionsOf(entity) is not { CanUpdate: true } || !entity.Has(AdminEntityOperations.Update))
        {
            throw new AdminMcpRefusal(AdminMcpErrorCodes.ToolUnavailable);
        }

        await access.EnsureOnDatabaseAsync(entity.Permission(AdminEntityVerbs.Update), cancellationToken).ConfigureAwait(false);
        var writes = services.GetRequiredService<IAdminMcpCall>().Writes;
        var view = access.View(entity);
        var (changes, referenceErrors) = await TypedAsync(entity, view, writes, raw, "changes", create: false, cancellationToken).ConfigureAwait(false);
        if (referenceErrors.Count > 0)
        {
            return Done(writes, entity, id, Invalid, changes.Keys, ErrorsOf(entity, referenceErrors), preview: !confirm);
        }

        // A bad, stale-format, wrong-length or wrong-type version is a conflict: the agent reads the row again.
        if (Version(view.Writes.TokenTypes, version) is not { } expected)
        {
            return Done(writes, entity, id, Conflict, changes.Keys, null, preview: !confirm);
        }

        var result = confirm
            ? await writes.UpdateAsync(entity, id, changes, expected, reason, cancellationToken).ConfigureAwait(false)
            : await writes.PreviewUpdateAsync(entity, id, changes, expected, reason, cancellationToken).ConfigureAwait(false);
        return Done(writes, entity, id, StatusOf(result, confirm), changes.Keys, Errors(entity, result), preview: !confirm);
    }

    private static async Task<AdminMcpResult<JsonObject>> ActionAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        var args = McpArguments.Read(request.Params?.Arguments, ActionKeys);
        var key = args.EntityKey();
        var actionId = args.String("action", required: true)!;
        var ids = ReadIds(args);
        var reason = Reason(args);
        var confirm = Confirm(args);

        var services = Services(request);
        var access = services.GetRequiredService<EntityAccess>();
        var entity = await access.ReadableAsync(key, cancellationToken).ConfigureAwait(false);
        if (access.OptedAction(entity, actionId) is not { } action)
        {
            throw new AdminMcpRefusal(AdminMcpErrorCodes.ToolUnavailable);
        }

        await access.EnsureOnDatabaseAsync(action.Permission, cancellationToken).ConfigureAwait(false);
        var delete = string.Equals(actionId, entity.Permission(AdminEntityVerbs.Delete), StringComparison.Ordinal);
        var restore = string.Equals(actionId, entity.Permission(AdminEntityVerbs.Restore), StringComparison.Ordinal);

        // A delete cannot be undone: 1 ID for each call. A restore and a row action take 1 ID.
        if (((delete || restore) && ids.Count != 1) || (!action.Scope.HasFlag(AdminActionScope.Bulk) && ids.Count > 1))
        {
            throw McpArguments.Invalid("ids");
        }

        var writes = services.GetRequiredService<IAdminMcpCall>().Writes;
        IReadOnlyList<McpActionRun> runs;
        string status;
        if (!confirm)
        {
            var previews = new List<McpActionRun>(ids.Count);
            foreach (var id in ids)
            {
                // The checks of the runner without the run: the catalog, the opt-in, the permission and the scope guard.
                var found = await writes.InScopeAsync(entity, id, deleted: restore, cancellationToken).ConfigureAwait(false);
                previews.Add(new McpActionRun(id, found ? Preview : NotFound, null));
            }

            runs = previews;
            status = Preview;
        }
        else
        {
            runs = await writes.RunActionAsync(entity, actionId, ids, reason, cancellationToken).ConfigureAwait(false);
            status = runs.All(r => r.Status == McpActionRun.Succeeded)
                ? Succeeded
                : runs is [{ Code: { } code }] && code is NotFound or InUse or Conflict or Duplicate or Invalid or Rejected ? code : Rejected;
        }

        writes.Record(entity, ids, status, preview: !confirm);
        var items = new JsonArray();
        foreach (var run in runs)
        {
            items.Add(new JsonObject { ["id"] = run.Id, ["status"] = run.Status, ["code"] = run.Code });
        }

        return AdminMcpResult.Ok(new JsonObject
        {
            ["status"] = status,
            ["entity"] = entity.Key,
            ["action"] = actionId,
            ["runs"] = items,
            ["not_run"] = new JsonArray([.. runs.Where(r => r.Status == McpActionRun.NotRun).Select(r => (JsonNode?)JsonValue.Create(r.Id))]),
        });
    }

    /// <summary>The raw <c>values</c> or <c>changes</c>: 1 to 50 member keys; a repeated key keeps its last value (the one that is checked and written).</summary>
    internal static Dictionary<string, JsonElement> ReadValues(McpArguments args, string name)
    {
        var root = args.Object(name) ?? throw McpArguments.Invalid(name);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var count = 0;
        foreach (var property in root.EnumerateObject())
        {
            if (++count > MaxValues || !McpArguments.IsMemberKey(property.Name))
            {
                throw McpArguments.Invalid(name);
            }

            result[property.Name] = property.Value;
        }

        return result.Count == 0 ? throw McpArguments.Invalid(name) : result;
    }

    private static string Reason(McpArguments args)
    {
        var reason = args.String("reason", required: true, max: MaxReason)!;
        return string.IsNullOrWhiteSpace(reason) || Sources.AdminMcpArgumentValidator.HasLoneSurrogate(reason) ? throw McpArguments.Invalid("reason") : reason;
    }

    private static bool Confirm(McpArguments args) =>
        args.Has("confirm") ? args.Bool("confirm") : throw McpArguments.Invalid("confirm");

    private static List<string> ReadIds(McpArguments args)
    {
        var array = args.Array("ids") ?? throw McpArguments.Invalid("ids");
        var ids = new List<string>();
        var i = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (i >= MaxIds)
            {
                throw McpArguments.Invalid("ids");
            }

            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 and <= McpArguments.MaxText } id || ids.Contains(id, StringComparer.Ordinal))
            {
                throw McpArguments.Invalid($"ids[{i.ToString(CultureInfo.InvariantCulture)}]");
            }

            ids.Add(id);
            i++;
        }

        return ids.Count == 0 ? throw McpArguments.Invalid("ids") : ids;
    }

    /// <summary>
    /// The typed values after the field rules of MCP: each key is an MCP-writable field of the verb, not read by the base
    /// scope of this admin, of the right JSON shape for its kind; each foreign key value is a row in the scope of its
    /// target (else an error <c>reference_not_found</c> on the key).
    /// </summary>
    private static async Task<(Dictionary<string, object?> Values, Dictionary<string, string> ReferenceErrors)> TypedAsync(
        AdminEntity entity,
        McpEntityView view,
        AdminMcpWrites writes,
        Dictionary<string, JsonElement> raw,
        string prefix,
        bool create,
        CancellationToken cancellationToken)
    {
        var writable = view.Writes.Writable(create);
        foreach (var key in raw.Keys)
        {
            if (!writable.Contains(key))
            {
                throw McpArguments.Invalid(PathOf(entity, prefix, key));
            }
        }

        if (writes.ScopeReads(entity, raw.Keys) is [var first, ..])
        {
            throw McpArguments.Invalid(PathOf(entity, prefix, first));
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, element) in raw)
        {
            values[key] = McpValues.ToClr(entity.Field(key)!, element, PathOf(entity, prefix, key));
        }

        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (value is not null && view.Writes.References.TryGetValue(key, out var target)
                && !await writes.ReferenceInScopeAsync(target, IdText(value), cancellationToken).ConfigureAwait(false))
            {
                errors[key] = AdminEntityErrorCodes.ReferenceNotFound;
            }
        }

        return (values, errors);
    }

    /// <summary>The key path for <c>argument</c>: only a field key that <c>describe_entity</c> shows, else null (agent text is not echoed).</summary>
    private static string? PathOf(AdminEntity entity, string prefix, string key) =>
        entity.DetailMembers.Any(m => string.Equals(m.Key, key, StringComparison.Ordinal)) ? $"{prefix}.{key}" : null;

    private static string IdText(object value) => value switch
    {
        Guid guid => guid.ToString("D"),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>The token values of a version text, typed as the tokens of the EF model; null for any mismatch.</summary>
    internal static IReadOnlyList<object?>? Version(IReadOnlyList<Type>? tokens, string text)
    {
        if (tokens is not { Count: > 0 } || !McpVersion.TryDecode(text, tokens.Count, out var values))
        {
            return null;
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            var type = tokens[i];
            var underlying = Nullable.GetUnderlyingType(type) ?? type;
            var fits = values[i] is { } value
                ? value.GetType() == underlying
                : !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
            if (!fits)
            {
                return null;
            }
        }

        return values;
    }

    private static string StatusOf(AdminEntityWriteResult result, bool confirm) => result.Status switch
    {
        AdminEntityWriteStatus.Succeeded => confirm ? Succeeded : Preview,
        AdminEntityWriteStatus.NotFound => NotFound,
        AdminEntityWriteStatus.Invalid => Invalid,
        AdminEntityWriteStatus.Conflict => Conflict,
        AdminEntityWriteStatus.InUse => InUse,
        AdminEntityWriteStatus.Duplicate => Duplicate,

        // The message of a rejection is host text: it is never copied.
        _ => Rejected,
    };

    /// <summary>The codes of the errors of the result by field key; an error of the row, or of a field that describe_entity does not show, is on <see cref="RowKey"/>.</summary>
    private static JsonObject? Errors(AdminEntity entity, AdminEntityWriteResult result)
    {
        if (result.Status != AdminEntityWriteStatus.Invalid)
        {
            return null;
        }

        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in result.Errors.Keys)
        {
            codes[key] = result.ErrorCodes.TryGetValue(key, out var code) ? code : AdminEntityErrorCodes.Rule;
        }

        return ErrorsOf(entity, codes.Count == 0 ? new Dictionary<string, string> { [string.Empty] = AdminEntityErrorCodes.Rule } : codes);
    }

    private static JsonObject ErrorsOf(AdminEntity entity, Dictionary<string, string> codes)
    {
        var errors = new JsonObject();
        foreach (var (key, code) in codes)
        {
            var shown = key.Length > 0 && entity.DetailMembers.Any(m => string.Equals(m.Key, key, StringComparison.Ordinal)) && McpArguments.IsMemberKey(key);
            var name = shown ? key : RowKey;
            if (!errors.ContainsKey(name))
            {
                errors[name] = code;
            }
        }

        return errors;
    }

    private static AdminMcpResult<JsonObject> Done(AdminMcpWrites writes, AdminEntity entity, string? id, string status, IEnumerable<string> fields, JsonObject? errors, bool preview)
    {
        writes.Record(entity, id is null ? [] : [id], status, preview);
        return AdminMcpResult.Ok(new JsonObject
        {
            ["status"] = status,
            ["entity"] = entity.Key,
            ["id"] = id,
            ["fields"] = new JsonArray([.. fields.Select(f => (JsonNode?)JsonValue.Create(f))]),
            ["errors"] = errors,
        });
    }
}
