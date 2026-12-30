using System.Collections.Frozen;
using System.Text.RegularExpressions;
using AdminKit.Modules;

namespace AdminKit.Entities;

/// <summary>
/// The registered entities, frozen with the module catalog. <see cref="Build"/> checks the rules
/// that need no EF model (E1, E7, E9 and the option calls); <see cref="CheckModel"/> checks the
/// rules against the EF model of each context (E2, E3 and the kind rules of the columns) when the
/// host starts. Both lists go to the options validation (docs/plans/entity-crud.md, section 11).
/// </summary>
internal sealed partial class AdminEntityCatalog
{
    /// <summary>The ID of the built-in module that owns the entities.</summary>
    public const string ModuleId = "entities";

    public const int MaxKeyLength = 40;

    public const int MaxMemberKeyLength = 50;

    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The largest <see cref="AdminEntity.ExportMaxRows"/>.</summary>
    public const int MaxExportRows = 1_000_000;

    /// <summary>The longest <see cref="AdminEntity.ExportTimeout"/>.</summary>
    public static readonly TimeSpan MaxExportTimeout = TimeSpan.FromHours(1);

    private readonly FrozenDictionary<string, AdminEntity> _byKey;
    private readonly object _modelLock = new();
    private IReadOnlyList<string>? _modelErrors;

    private AdminEntityCatalog(IReadOnlyList<AdminEntity> entities, IReadOnlyList<string> errors)
    {
        Entities = entities;
        Errors = errors;
        _byKey = entities.ToFrozenDictionary(e => e.Key, StringComparer.Ordinal);
    }

    /// <summary>The entities with a valid, unique key, in registration order.</summary>
    public IReadOnlyList<AdminEntity> Entities { get; }

    /// <summary>The errors that need no EF model.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>The entity with exactly this key (ordinal, case-sensitive), or null.</summary>
    public AdminEntity? Find(string? key) => key is not null && _byKey.TryGetValue(key, out var entity) ? entity : null;

    public static bool IsValidKey(string? key) => key is { Length: > 0 and <= MaxKeyLength } && IdPattern().IsMatch(key);

    /// <param name="registered">The entities of the <c>AddEntity</c> calls.</param>
    /// <param name="menuGroups">The IDs of the registered menu groups (E7).</param>
    /// <param name="actions">The valid actions of the module catalog (E7: an action on entity rows names a registered entity).</param>
    /// <param name="permissions">The names of the registered permissions (E7: a row link names a registered permission), or null to skip that check.</param>
    public static AdminEntityCatalog Build(IEnumerable<AdminEntity> registered, IEnumerable<string> menuGroups, IEnumerable<AdminActionEntry>? actions = null, IEnumerable<string>? permissions = null)
    {
        ArgumentNullException.ThrowIfNull(registered);
        ArgumentNullException.ThrowIfNull(menuGroups);
        var groups = menuGroups.ToHashSet(StringComparer.Ordinal);
        var known = permissions?.ToHashSet(StringComparer.Ordinal);
        var errors = new List<string>();
        var entities = new List<AdminEntity>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in registered)
        {
            // E1.
            if (!IsValidKey(entity.Key))
            {
                errors.Add($"{entity.Name}: the key is not valid. Use ^[a-z][a-z0-9_]*$, 1 to {MaxKeyLength} characters.");
            }
            else if (!keys.Add(entity.Key))
            {
                errors.Add($"{entity.Name}: the key '{entity.Key}' is already registered. Register an entity once.");
            }
            else
            {
                entities.Add(entity);
            }

            errors.AddRange(entity.RegistrationErrors.Select(e => $"{entity.Name}: {e}"));
            CheckOptions(entity, errors);
            CheckMembers(entity, errors);

            // E7: the menu group.
            if (entity.MenuGroup is { } group && !groups.Contains(group))
            {
                errors.Add($"{entity.Name}: MenuGroup '{group}' is not a registered menu group.");
            }

            CheckSensitivity(entity, errors);
            CheckActions(entity, errors);
            CheckRowLinks(entity, known, errors);
        }

        // E7: an action on entity rows of another module names a registered entity.
        foreach (var action in actions ?? [])
        {
            if (action.Action.TargetType == typeof(AdminEntityRef) && action.Action.EntityKey is { } key && !keys.Contains(key))
            {
                errors.Add($"{action.Module.Name}: the action '{action.Action.Id}' has the entity key '{key}', which is not registered. Register the entity with AddEntity.");
            }
        }

        // A reference to a registered entity of the same context reads through its base scope.
        foreach (var reference in entities.SelectMany(e => e.Fields.Select(f => (Entity: e, f.Reference))).Where(x => x.Reference is not null))
        {
            var target = entities.FirstOrDefault(t => t.EntityType == reference.Reference!.TargetType && t.ContextType == reference.Entity.ContextType);
            reference.Reference!.Target = target;

            // E9: the display text shows on the list, the detail page and the export, and the picker
            // searches it, so it must not read a sensitive member of the target.
            if (target is not null)
            {
                var sensitive = target.Columns.Concat(target.Fields).Where(m => m.Sensitive).Select(m => m.Key).Concat(target.SensitiveKeys).ToHashSet(StringComparer.Ordinal);
                foreach (var key in reference.Reference.Reads.Where(sensitive.Contains).Order(StringComparer.Ordinal))
                {
                    errors.Add($"{reference.Entity.Name}: the display or search expression of Reference<{target.EntityType.Name}> reads the sensitive member '{key}' of {target.Name}. Show and search a member that is not sensitive.");
                }
            }
        }

        return new AdminEntityCatalog(entities, errors);
    }

    /// <summary>
    /// The errors of the EF model checks and of the kind rules, once per catalog (the first call
    /// checks; no database query). It also sets the JSON kinds of the members.
    /// </summary>
    public IReadOnlyList<string> CheckModel(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        lock (_modelLock)
        {
            if (_modelErrors is null)
            {
                var errors = new List<string>();
                foreach (var entity in Entities)
                {
                    entity.CheckModel(services, errors, Entities);
                    CheckKinds(entity, errors);
                }

                _modelErrors = errors;
            }

            return _modelErrors;
        }
    }

    private static void CheckOptions(AdminEntity entity, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(entity.DisplayName))
        {
            errors.Add($"{entity.Name}: DisplayName is empty.");
        }

        if (!entity.Has(AdminEntityOperations.Read))
        {
            errors.Add($"{entity.Name}: Operations must include Read.");
        }

        var all = AdminEntityVerbs.All.Aggregate(AdminEntityOperations.None, (a, o) => a | o.Operation);
        if ((entity.Operations & ~all) != 0)
        {
            errors.Add($"{entity.Name}: Operations has the unknown value {(int)(entity.Operations & ~all)}.");
        }

        if (entity.Timeout < MinTimeout || entity.Timeout > MaxTimeout)
        {
            errors.Add($"{entity.Name}: Timeout is {entity.Timeout}. Use 1 second to 5 minutes.");
        }

        if (entity.ExportMaxRows is < 1 or > MaxExportRows)
        {
            errors.Add($"{entity.Name}: ExportMaxRows is {entity.ExportMaxRows}. Use 1 to {MaxExportRows}.");
        }

        if (entity.ExportTimeout < MinTimeout || entity.ExportTimeout > MaxExportTimeout)
        {
            errors.Add($"{entity.Name}: ExportTimeout is {entity.ExportTimeout}. Use 1 second to 1 hour.");
        }

        if (!Enum.IsDefined(entity.Count))
        {
            errors.Add($"{entity.Name}: Count {(int)entity.Count} is not a count mode.");
        }

        foreach (var operation in entity.PermissionOverrides.Keys)
        {
            if (AdminEntityVerbs.All.All(o => o.Operation != operation))
            {
                errors.Add($"{entity.Name}: Permission({operation}) names more than one operation, or none. Call it once per operation.");
            }
            else if (!entity.Has(operation))
            {
                errors.Add($"{entity.Name}: Permission({operation}) changes an operation that Operations does not enable.");
            }
        }
    }

    private static void CheckMembers(AdminEntity entity, List<string> errors)
    {
        if (entity.Columns.Count == 0)
        {
            errors.Add($"{entity.Name}: the entity has no column. Add at least one with e.Column(...).");
        }

        CheckKeys(entity, entity.Columns, "column", errors);
        CheckKeys(entity, entity.Fields, "field", errors);
        var children = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in entity.Children)
        {
            if (!children.Add(set.Key))
            {
                errors.Add($"{entity.Name}: the children '{set.Key}' are registered twice.");
            }

            if (string.IsNullOrWhiteSpace(set.Label))
            {
                errors.Add($"{entity.Name}: the children '{set.Key}' have no label.");
            }
        }

        if (entity.Columns.Count(c => c.DefaultSort) > 1)
        {
            errors.Add($"{entity.Name}: more than one column has DefaultSort.");
        }

        foreach (var member in entity.Fields.Where(f => f.Searchable || f.Sortable || f.Filter is not null))
        {
            errors.Add($"{entity.Name}: the field '{member.Key}' has a list option; search, sort and filter are for columns.");
        }
    }

    private static void CheckKeys(AdminEntity entity, IReadOnlyList<AdminEntityMember> members, string what, List<string> errors)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members)
        {
            if (member.Key.Length > MaxMemberKeyLength || !IdPattern().IsMatch(member.Key))
            {
                errors.Add($"{entity.Name}: the {what} key '{member.Key}' is not valid. Use ^[a-z][a-z0-9_]*$, at most {MaxMemberKeyLength} characters.");
            }
            else if (!keys.Add(member.Key))
            {
                errors.Add($"{entity.Name}: the {what} '{member.Key}' is registered twice.");
            }

            if (string.IsNullOrWhiteSpace(member.Label))
            {
                errors.Add($"{entity.Name}: the {what} '{member.Key}' has no label.");
            }
        }
    }

    /// <summary>
    /// E9. Sensitivity belongs to the member key: <c>e.Sensitive</c> or <c>.Sensitive()</c> on one
    /// registration marks it, and a computed member that reads a sensitive member is sensitive too.
    /// A member registered twice with <c>.Sensitive()</c> on one registration only is an error (mark
    /// both, or use <c>e.Sensitive</c>). A sensitive member has no search, filter or sort, and the
    /// title reads no sensitive member.
    /// </summary>
    private static void CheckSensitivity(AdminEntity entity, List<string> errors)
    {
        var members = entity.Columns.Concat(entity.Fields).ToList();
        var marked = new HashSet<string>(entity.SensitiveKeys, StringComparer.Ordinal);
        marked.UnionWith(members.Where(m => m.MarkedSensitive).Select(m => m.Key));

        foreach (var key in members.Where(m => m.MarkedSensitive && !entity.SensitiveKeys.Contains(m.Key)).Select(m => m.Key).Distinct(StringComparer.Ordinal))
        {
            if (members.Any(m => m.Key == key && !m.MarkedSensitive))
            {
                errors.Add($"{entity.Name}: the member '{key}' is Sensitive() on one registration and plain on another. Mark every registration, or use e.Sensitive(...).");
            }
        }

        foreach (var member in members)
        {
            member.Sensitive = marked.Contains(member.Key) || member.Reads.Overlaps(marked);
            if (member.Sensitive && (member.Searchable || member.Sortable || member.Filter is not null))
            {
                errors.Add($"{entity.Name}: the member '{member.Key}' is sensitive and cannot have Search(), Sort() or Filter(): they let an admin with read guess the value.");
            }

            if (member.Sensitive && member.AuditValues)
            {
                errors.Add($"{entity.Name}: the member '{member.Key}' is sensitive and cannot have AuditValues(): the audit log keeps its entries for a long time.");
            }
        }

        if (entity.TitleReads.Overlaps(marked))
        {
            errors.Add($"{entity.Name}: the title reads a sensitive member. Use a title without sensitive members.");
        }
    }

    /// <summary>
    /// E7 for <c>e.AddAction</c>: the ID is <c>entities.&lt;key&gt;.&lt;verb&gt;</c> and the entity key
    /// is null or this entity. The module catalog checks the other rules (title, run, scope,
    /// permission, unique ID).
    /// </summary>
    private static void CheckActions(AdminEntity entity, List<string> errors)
    {
        var prefix = entity.Permission(string.Empty);
        foreach (var action in entity.HostActions)
        {
            var id = action.Id ?? string.Empty;
            if (!id.StartsWith(prefix, StringComparison.Ordinal) || !IdPattern().IsMatch(id[prefix.Length..]))
            {
                errors.Add($"{entity.Name}: the action '{id}' has an ID that is not valid. Use '{prefix}<verb>' (^[a-z][a-z0-9_]*$).");
            }

            if (action.EntityKey is { } key && !string.Equals(key, entity.Key, StringComparison.Ordinal))
            {
                errors.Add($"{entity.Name}: the action '{id}' has the entity key '{key}'. Leave it null or use '{entity.Key}'.");
            }
        }
    }

    /// <summary>E7 for <c>e.AddRowLink</c>: the permission, when set, is a registered permission (as for an action).</summary>
    private static void CheckRowLinks(AdminEntity entity, HashSet<string>? known, List<string> errors)
    {
        if (known is null)
        {
            return;
        }

        foreach (var link in entity.RowLinks)
        {
            if (link.Permission is { } permission && !known.Contains(permission))
            {
                errors.Add($"{entity.Name}: the row link '{link.Label}' needs the permission '{permission}', which is not registered. Register it with AddPermission in its module.");
            }
        }
    }

    // E3 (kinds): after the model check, which sets the JSON kinds.
    private static void CheckKinds(AdminEntity entity, List<string> errors)
    {
        foreach (var field in entity.Fields.Where(f => f.Kind != AdminEntityKind.Unsupported))
        {
            var text = field.Kind is AdminEntityKind.Text or AdminEntityKind.Json;
            if (!text && (field.RuleMaxLength is not null || field.RulePattern is not null))
            {
                errors.Add($"{entity.Name}: the field '{field.Key}' has MaxLength() or Pattern(), which are for text fields only (its kind is {field.Kind}).");
            }

            if (field.Multiline && field.Kind != AdminEntityKind.Text)
            {
                errors.Add($"{entity.Name}: the field '{field.Key}' has Multiline(), which is for text fields only (its kind is {field.Kind}).");
            }

            if (field.Select is { } select)
            {
                CheckSelect(entity, field, select, errors);
            }

            if (field.RuleMin is not null && field.Kind is not (AdminEntityKind.Number or AdminEntityKind.DateTime or AdminEntityKind.Date or AdminEntityKind.Time))
            {
                errors.Add($"{entity.Name}: the field '{field.Key}' has Range(), which is for numbers, dates and times only (its kind is {field.Kind}).");
            }
        }

        // A member of an unsupported kind already has its error.
        foreach (var column in entity.Columns.Where(c => c.Kind != AdminEntityKind.Unsupported))
        {
            if (column.Searchable && column.Kind != AdminEntityKind.Text)
            {
                errors.Add($"{entity.Name}: the column '{column.Key}' has Search(), which is for text columns only (its kind is {column.Kind}).");
            }

            if (column.Filter is { } filter && (!Enum.IsDefined(filter) || !AdminEntityMember.Fits(column.Kind, column.FilterKind!.Value)))
            {
                errors.Add($"{entity.Name}: the column '{column.Key}' has the filter {filter}, which does not fit its kind {column.Kind}.");
            }

            if (column.Sortable && column.Kind is AdminEntityKind.Json or AdminEntityKind.LatLng)
            {
                errors.Add($"{entity.Name}: the column '{column.Key}' has Sort(), which is not for the kind {column.Kind}.");
            }

            if (column.Chips is not null && column.Kind is AdminEntityKind.Json or AdminEntityKind.LatLng)
            {
                errors.Add($"{entity.Name}: the column '{column.Key}' has Chip(), which is not for the kind {column.Kind}.");
            }

            if (column.HasChoices && column.FilterKind is AdminFilterKind.Contains or AdminFilterKind.Range)
            {
                errors.Add($"{entity.Name}: the column '{column.Key}' has options or chips and the filter {column.FilterKind}. Use Filter() or Filter(AdminFilterKind.Exact): the filter is a select.");
            }
        }
    }

    /// <summary>A select field: a kind with a fixed set of values, options or a source, and no other editor.</summary>
    private static void CheckSelect(AdminEntity entity, AdminEntityMember field, AdminEntitySelect select, List<string> errors)
    {
        if (field.Kind is not (AdminEntityKind.Text or AdminEntityKind.Number or AdminEntityKind.Choice or AdminEntityKind.Id))
        {
            errors.Add($"{entity.Name}: the field '{field.Key}' has Option() or Options(), which are for text, numbers, enums and IDs only (its kind is {field.Kind}).");
        }

        if (select.Source is null && select.Static.Count == 0)
        {
            errors.Add($"{entity.Name}: the field '{field.Key}' has NoneOption() but no Option() or Options().");
        }

        if (field.Reference is not null || field.Multiline)
        {
            errors.Add($"{entity.Name}: the field '{field.Key}' has Option() or Options() and also Reference() or Multiline(). Use one editor.");
        }

        foreach (var choice in select.Static.Where(c => c.Value.GetType() != field.Underlying))
        {
            errors.Add($"{entity.Name}: the field '{field.Key}' has an option of the type {choice.Value.GetType().Name}, not {field.Underlying.Name}.");
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
