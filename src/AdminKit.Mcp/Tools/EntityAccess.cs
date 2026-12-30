using System.Text.Json.Nodes;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using AdminKit.Modules;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace AdminKit.Mcp.Tools;

/// <summary>
/// The entities of the read tools for the caller (scoped): the resolution (an excluded key is the same as an
/// unknown key), the access flags of the token, and the describe output. It reads no row.
/// </summary>
internal sealed partial class EntityAccess(
    AdminEntityCatalog catalog,
    AdminMcpOptions options,
    IAdminAuthorization authorization,
    AdminEntityValues values,
    IStringLocalizer<AdminKitStrings> strings,
    AdminModuleCatalog modules,
    McpEntityExposure exposure,
    IAdminMcpCall call,
    IAdminUnitOfWork unitOfWork,
    ILogger<EntityAccess> logger)
{
    /// <summary>The registered entity of the key that is not excluded.</summary>
    /// <exception cref="AdminMcpRefusal"><c>entity_not_found</c> for an unknown or an excluded key (the same answer).</exception>
    public AdminEntity Resolve(string key) =>
        catalog.Find(key) is { } entity && !options.Excluded.Contains(entity.Key)
            ? entity
            : throw new AdminMcpRefusal(AdminMcpErrorCodes.EntityNotFound);

    /// <summary>The entity, after <c>entities.&lt;key&gt;.read</c>.</summary>
    public async Task<AdminEntity> ReadableAsync(string key, CancellationToken cancellationToken)
    {
        var entity = Resolve(key);
        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        return entity;
    }

    public McpEntityView View(AdminEntity entity) => exposure.View(entity);

    /// <summary>The <c>.update</c> permission on the database path (a short unit of work), before a reveal.</summary>
    public Task EnsureUpdateOnDatabaseAsync(AdminEntity entity, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            async ct =>
            {
                await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Update), ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>A permission on the database path (a short unit of work), before a write.</summary>
    public Task EnsureOnDatabaseAsync(string permission, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            async ct =>
            {
                await authorization.EnsurePermissionAsync(permission, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>The MCP opt-ins of the entity, or null.</summary>
    public AdminMcpEntityOptions? OptionsOf(AdminEntity entity) => Options(entity);

    /// <summary>The permission and scope of an action of the entity that the host opted in to, or null.</summary>
    public (string Permission, AdminActionScope Scope)? OptedAction(AdminEntity entity, string id)
    {
        if (Options(entity) is not { } opts || !opts.Actions.Contains(id))
        {
            return null;
        }

        if (AdminEntityActions.For(entity).FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal)) is { } own)
        {
            return (own.Permission, own.Scope);
        }

        return modules.Actions.FirstOrDefault(a => a.FitsEntity(entity.Key) && string.Equals(a.Action.Id, id, StringComparison.Ordinal)) is { } entry
            ? (entry.Action.Permission, entry.Action.Scope)
            : null;
    }

    /// <summary>True when the entity opted in to the reveal.</summary>
    public bool CanReveal(AdminEntity entity) => Options(entity)?.CanReveal == true;

    /// <summary>The items of <c>list_entities</c>: the entities that the admin can read, in registration order.</summary>
    public async Task<JsonArray> ListAsync(CancellationToken cancellationToken)
    {
        var items = new JsonArray();
        foreach (var entity in catalog.Entities.Where(e => !options.Excluded.Contains(e.Key)))
        {
            if (!await Has(entity, AdminEntityVerbs.Read, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            items.Add(new JsonObject
            {
                ["key"] = entity.Key,
                ["display_name"] = values.Label(entity, entity.DisplayName),
                ["access"] = await AccessAsync(entity, cancellationToken).ConfigureAwait(false),
            });
        }

        return items;
    }

    /// <summary>The access flags: each one is "this token can do it now".</summary>
    public async Task<JsonObject> AccessAsync(AdminEntity entity, CancellationToken cancellationToken)
    {
        var opts = Options(entity);
        var writer = !call.ReadOnly;
        var update = await Has(entity, AdminEntityVerbs.Update, cancellationToken).ConfigureAwait(false);
        var actions = new JsonArray();
        foreach (var action in await ActionsAsync(entity, cancellationToken).ConfigureAwait(false))
        {
            actions.Add(action.Id);
        }

        return new JsonObject
        {
            ["create"] = writer && opts?.CanCreate == true && entity.Has(AdminEntityOperations.Create) && await Has(entity, AdminEntityVerbs.Create, cancellationToken).ConfigureAwait(false),
            ["update"] = writer && opts?.CanUpdate == true && entity.Has(AdminEntityOperations.Update) && update,
            ["actions"] = actions,
            ["reveal"] = writer && opts?.CanReveal == true && entity.Has(AdminEntityOperations.Update) && update,
            ["deleted_rows"] = entity.CanRestore && await Has(entity, AdminEntityVerbs.Delete, cancellationToken).ConfigureAwait(false),
            ["unlimited_rows"] = await Has(entity, AdminEntityVerbs.Export, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>The output of <c>describe_entity</c>.</summary>
    public async Task<JsonObject> DescribeAsync(AdminEntity entity, CancellationToken cancellationToken)
    {
        var view = View(entity);
        var access = await AccessAsync(entity, cancellationToken).ConfigureAwait(false);
        var create = access["create"]!.GetValue<bool>();
        var update = access["update"]!.GetValue<bool>();
        var reveal = access["reveal"]!.GetValue<bool>();

        // A column and a field with one key share one select: its source runs once in this call.
        var loaded = new Dictionary<AdminEntitySelect, IReadOnlyList<AdminEntityChoice>?>();
        var columns = new JsonArray();
        foreach (var column in entity.Columns)
        {
            var crosses = view.CrossingKeys.Contains(column.Key);
            var item = await MemberAsync(entity, view, column, reveal, loaded, cancellationToken).ConfigureAwait(false);
            item["sortable"] = column.Sortable && !crosses;
            item["default_sort"] = column.DefaultSort && !crosses ? (column.DefaultDescending ? "desc" : "asc") : null;
            item["filter"] = crosses || column.Sensitive ? null : McpValues.FilterName(column.FilterKind);
            item["reference"] = await ReferenceAsync(view, column, cancellationToken).ConfigureAwait(false);
            columns.Add(item);
        }

        var fields = new JsonArray();
        foreach (var field in entity.DetailMembers)
        {
            var crosses = view.CrossingKeys.Contains(field.Key);
            var item = await MemberAsync(entity, view, field, reveal, loaded, cancellationToken).ConfigureAwait(false);
            item["reference"] = await ReferenceAsync(view, field, cancellationToken).ConfigureAwait(false);
            // The MCP-writable fields (ADR-0024, amendment "entity write tools"), not every field that the form can write.
            var onCreate = create && !crosses && entity.Fields.Contains(field) && view.Writes.OnCreate.Contains(field.Key);
            var onUpdate = update && !crosses && entity.Fields.Contains(field) && view.Writes.OnUpdate.Contains(field.Key);
            item["writable_on_create"] = onCreate;
            item["writable_on_update"] = onUpdate;
            if (onCreate || onUpdate)
            {
                item["required"] = field.IsRequired;
                item["max_length"] = field.MaxLength;
                item["min"] = McpValues.ToJson(field.RuleMin, McpValues.ListLength, list: true, out _, out _);
                item["max"] = McpValues.ToJson(field.RuleMax, McpValues.ListLength, list: true, out _, out _);
                item["target_entity"] = view.Writes.References.TryGetValue(field.Key, out var target) ? target.Key : null;
            }

            fields.Add(item);
        }

        var children = new JsonArray();
        foreach (var set in entity.Children)
        {
            if (!await ChildVisibleAsync(view, set.Key, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var masked = view.Child(set.Key)!.MaskedColumns;
            var childColumns = new JsonArray();
            foreach (var column in set.Columns)
            {
                childColumns.Add(new JsonObject
                {
                    ["key"] = column.Key,
                    ["label"] = values.Label(entity, column.Label),
                    ["kind"] = McpValues.KindName(column.Kind),
                    ["sensitive"] = masked.Contains(column.Key),
                });
            }

            children.Add(new JsonObject
            {
                ["key"] = set.Key,
                ["label"] = values.Label(entity, set.Label),
                ["max_rows"] = AdminMcpRows.MaxChildRows,
                ["columns"] = childColumns,
            });
        }

        var actions = new JsonArray();
        foreach (var action in await ActionsAsync(entity, cancellationToken).ConfigureAwait(false))
        {
            actions.Add(new JsonObject
            {
                ["id"] = action.Id,
                ["title"] = action.Title,
                ["requires_reason"] = action.RequiresReason,
                ["scope"] = action.Scope == AdminActionScope.Bulk ? "bulk" : "row",
            });
        }

        return new JsonObject
        {
            ["key"] = entity.Key,
            ["display_name"] = values.Label(entity, entity.DisplayName),
            ["access"] = access,
            ["count"] = entity.Count == AdminEntityCount.None ? "none" : "exact",
            ["search"] = entity.Columns.Any(c => c.Searchable) && !view.SearchRefused,
            ["columns"] = columns,
            ["fields"] = fields,
            ["children"] = children,
            ["actions"] = actions,
        };
    }

    /// <summary>True when <c>get_row</c> returns the child table for this admin.</summary>
    public async Task<bool> ChildVisibleAsync(McpEntityView view, string key, CancellationToken cancellationToken)
    {
        if (view.Child(key) is not { StaticallyOmitted: false } child)
        {
            return false;
        }

        foreach (var registration in child.Registrations)
        {
            if (!await Has(registration, AdminEntityVerbs.Read, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// One column or field. <c>choices</c> has the allowed values: the options of a select (in the value form of the
    /// tools), else the names of an enum; <c>options</c> has the options of a select with their labels. A sensitive or
    /// crossing member shows no options. A source that fails or times out leaves only that member without options
    /// (logged); the write tools still check the options.
    /// </summary>
    private async Task<JsonObject> MemberAsync(AdminEntity entity, McpEntityView view, AdminEntityMember member, bool reveal, Dictionary<AdminEntitySelect, IReadOnlyList<AdminEntityChoice>?> loaded, CancellationToken cancellationToken)
    {
        var crosses = view.CrossingKeys.Contains(member.Key);
        JsonArray? choices = member.Kind == AdminEntityKind.Choice ? new JsonArray([.. Enum.GetNames(member.Underlying).Select(n => (JsonNode?)JsonValue.Create(n))]) : null;
        JsonArray? options = null;
        if (member.Select is { } select && !member.Sensitive && !crosses)
        {
            if (!loaded.TryGetValue(select, out var list))
            {
                try
                {
                    list = await call.Rows.ChoicesAsync(entity, member, cancellationToken).ConfigureAwait(false);
                }
                catch (AdminEntityException ex)
                {
                    LogOptionsFailed(logger, entity.Key, member.Key, ex.TimedOut);
                    list = null;
                }

                loaded[select] = list;
            }

            choices = list is null ? null : new JsonArray([.. list.Select(c => McpValues.ToJson(c.Value, McpValues.ListLength, list: true, out _, out _))]);
            options = list is null ? null : new JsonArray([.. list.Select(c => (JsonNode?)new JsonObject
            {
                ["value"] = McpValues.ToJson(c.Value, McpValues.ListLength, list: true, out _, out _),
                ["label"] = values.Label(entity, c.Label),
            })]);
        }

        return new JsonObject
        {
            ["key"] = member.Key,
            ["label"] = values.Label(entity, member.Label),
            ["kind"] = McpValues.KindName(member.Kind),
            ["sensitive"] = member.Sensitive || crosses,
            ["revealable"] = reveal && view.Revealable(member),
            ["choices"] = choices,
            ["options"] = options,
        };
    }

    // The target key only for a registered target that is not excluded, whose text MCP shows, and that the admin can read.
    private async Task<JsonObject?> ReferenceAsync(McpEntityView view, AdminEntityMember member, CancellationToken cancellationToken)
    {
        if (member.Reference is not { } reference)
        {
            return null;
        }

        var target = reference.Target is { } t && !options.Excluded.Contains(t.Key) && !view.HiddenReferences.Contains(reference)
            && await Has(t, AdminEntityVerbs.Read, cancellationToken).ConfigureAwait(false)
            ? t.Key
            : null;
        return new JsonObject { ["entity"] = target };
    }

    /// <summary>The opt-in actions that the token may run now (none for a read-only token), in the order of the opt-in.</summary>
    private async Task<List<(string Id, string Title, bool RequiresReason, AdminActionScope Scope)>> ActionsAsync(AdminEntity entity, CancellationToken cancellationToken)
    {
        var result = new List<(string, string, bool, AdminActionScope)>();
        if (call.ReadOnly || Options(entity) is not { } opts)
        {
            return result;
        }

        var known = new Dictionary<string, (string Title, string Permission, bool RequiresReason, AdminActionScope Scope)>(StringComparer.Ordinal);
        foreach (var action in AdminEntityActions.For(entity))
        {
            known.TryAdd(action.Id, (Text(entity, action.Title), action.Permission, action.RequiresReason, action.Scope));
        }

        foreach (var entry in modules.Actions.Where(a => a.FitsEntity(entity.Key)))
        {
            known.TryAdd(entry.Action.Id, (Text(entity, entry.Action.Title), entry.Action.Permission, entry.Action.RequiresReason, entry.Action.Scope));
        }

        foreach (var id in opts.Actions.Order(StringComparer.Ordinal))
        {
            if (known.TryGetValue(id, out var action) && await authorization.HasPermissionAsync(action.Permission, cancellationToken).ConfigureAwait(false))
            {
                result.Add((id, action.Title, action.RequiresReason, action.Scope));
            }
        }

        return result;
    }

    private string Text(AdminEntity entity, string title)
    {
        var text = values.Label(entity, title);
        return string.Equals(text, title, StringComparison.Ordinal) ? strings[title] : text;
    }

    private AdminMcpEntityOptions? Options(AdminEntity entity) => options.Entities.TryGetValue(entity.Key, out var opts) ? opts : null;

    private Task<bool> Has(AdminEntity entity, string verb, CancellationToken cancellationToken) =>
        authorization.HasPermissionAsync(entity.Permission(verb), cancellationToken);

    [LoggerMessage(EventId = 2517, Level = LogLevel.Warning, Message = "AdminKit MCP: describe_entity shows no options for the member '{Member}' of the entity '{Entity}': the option source failed (timed out: {TimedOut}).")]
    private static partial void LogOptionsFailed(ILogger logger, string entity, string member, bool timedOut);
}
