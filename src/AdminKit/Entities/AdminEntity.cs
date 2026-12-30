using AdminKit.Authorization;
using AdminKit.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AdminKit.Entities;

/// <summary>The verbs of the permissions <c>entities.&lt;key&gt;.&lt;verb&gt;</c>.</summary>
internal static class AdminEntityVerbs
{
    public const string Read = "read";
    public const string Create = "create";
    public const string Update = "update";
    public const string Delete = "delete";
    public const string Export = "export";

    /// <summary>The audit action of a restore (its permission is <see cref="Delete"/>).</summary>
    public const string Restore = "restore";

    /// <summary>The operations in permission order, with their verb, description key and default roles and sensitivity.</summary>
    public static readonly IReadOnlyList<(AdminEntityOperations Operation, string Verb, string Description, AdminBuiltInRoles GrantTo, bool Sensitive)> All =
    [
        (AdminEntityOperations.Read, Read, "PermissionEntitiesRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager, false),
        (AdminEntityOperations.Create, Create, "PermissionEntitiesCreate", AdminBuiltInRoles.Admin, false),
        (AdminEntityOperations.Update, Update, "PermissionEntitiesUpdate", AdminBuiltInRoles.Admin, false),
        (AdminEntityOperations.Delete, Delete, "PermissionEntitiesDelete", AdminBuiltInRoles.Admin, false),
        (AdminEntityOperations.Export, Export, "PermissionEntitiesExport", AdminBuiltInRoles.Admin, true),
    ];
}

/// <summary>
/// A registered host entity: a copy of its options, taken at registration, and the typed runtime
/// (<see cref="AdminEntity{TContext, TEntity}"/>) that reads it through the host <c>DbContext</c>.
/// </summary>
internal abstract class AdminEntity
{
    private protected AdminEntity(string key, Type contextType, Type entityType)
    {
        Key = key;
        ContextType = contextType;
        EntityType = entityType;
    }

    /// <summary>The key: the route segment and the permission scope.</summary>
    public string Key { get; }

    public Type ContextType { get; }

    public Type EntityType { get; }

    public string DisplayName { get; private protected set; } = string.Empty;

    public Type? Strings { get; private protected set; }

    public string? Icon { get; private protected set; }

    public int Order { get; private protected set; }

    public string? MenuGroup { get; private protected set; }

    public AdminEntityOperations Operations { get; private protected set; }

    public AdminEntityCount Count { get; private protected set; }

    public TimeSpan Timeout { get; private protected set; }

    public IReadOnlyList<AdminEntityMember> Columns { get; private protected set; } = [];

    public IReadOnlyList<AdminEntityMember> Fields { get; private protected set; } = [];

    public IReadOnlyList<AdminEntityChildSet> Children { get; private protected set; } = [];

    /// <summary>The member of <c>SoftDelete</c> (a nullable time or a Boolean), or null: a delete then removes the row.</summary>
    public AdminEntityMember? SoftDelete { get; private protected set; }

    /// <summary>The name of the host query filter of the soft delete, or null.</summary>
    public string? SoftDeleteFilter { get; private protected set; }

    /// <summary>The actions of <c>e.AddAction</c>, in call order.</summary>
    public IReadOnlyList<AdminActionDefinition<AdminEntityRef>> HostActions { get; private protected set; } = [];

    /// <summary>The links of <c>e.AddRowLink</c>, in call order.</summary>
    public IReadOnlyList<AdminEntityRowLink> RowLinks { get; private protected set; } = [];

    /// <summary>The most rows of one CSV export.</summary>
    public int ExportMaxRows { get; private protected set; }

    /// <summary>The time limit of one CSV export.</summary>
    public TimeSpan ExportTimeout { get; private protected set; }

    /// <summary>
    /// True when the list can show the deleted rows and a row can be restored: a soft delete with a
    /// named host query filter, the Delete operation, and no handler (a restore is a write, and
    /// <see cref="IAdminEntityHandler{TEntity}"/> has no restore). Without a filter name AdminKit
    /// never ignores the host query filters.
    /// </summary>
    public bool CanRestore => SoftDelete is not null && SoftDeleteFilter is not null && Has(AdminEntityOperations.Delete) && !HasHandler;

    /// <summary>The columns of the CSV export: the list columns without the sensitive members.</summary>
    public IReadOnlyList<AdminEntityMember> ExportColumns => [.. Columns.Where(c => !c.Sensitive)];

    /// <summary>True when the writes go to a host <see cref="IAdminEntityHandler{TEntity}"/> (keyed by the entity key) instead of the context.</summary>
    public bool HasHandler { get; private protected set; }

    /// <summary>The fields that the form can write on create (<paramref name="create"/>) or on update, in registration order.</summary>
    public IEnumerable<AdminEntityMember> WritableFields(bool create) => Fields.Where(f => f.CanWrite(create));

    /// <summary>The field with the key, or null.</summary>
    public AdminEntityMember? Field(string? key) => Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));

    /// <summary>The keys that <c>e.Sensitive(...)</c> marked.</summary>
    public IReadOnlySet<string> SensitiveKeys { get; private protected set; } = new HashSet<string>();

    /// <summary>The title expression (<c>TEntity -&gt; TValue</c>), or null without a title.</summary>
    public System.Linq.Expressions.LambdaExpression? TitleGetter { get; private protected set; }

    /// <summary>The keys that the title reads, or empty without a title.</summary>
    public IReadOnlySet<string> TitleReads { get; private protected set; } = new HashSet<string>();

    public IReadOnlyDictionary<AdminEntityOperations, (AdminBuiltInRoles GrantTo, bool Sensitive)> PermissionOverrides { get; private protected set; } =
        new Dictionary<AdminEntityOperations, (AdminBuiltInRoles, bool)>();

    /// <summary>The errors of the option calls.</summary>
    public IReadOnlyList<string> RegistrationErrors { get; private protected set; } = [];

    /// <summary>The fields of the detail page: the registered fields, or the columns without fields.</summary>
    public IReadOnlyList<AdminEntityMember> DetailMembers => Fields.Count > 0 ? Fields : Columns;

    /// <summary>"Entity 'key' (EntityType)", the start of every error line of this entity.</summary>
    public string Name => $"Entity '{Key}' ({EntityType.FullName})";

    /// <summary>The permission <c>entities.&lt;key&gt;.&lt;verb&gt;</c>.</summary>
    public string Permission(string verb) => $"{AdminEntityCatalog.ModuleId}.{Key}.{verb}";

    public bool Has(AdminEntityOperations operation) => (Operations & operation) == operation;

    public AdminEntityMember? Column(string? key) => Columns.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));

    /// <summary>Checks the registration against the EF model of the context (E2, E3), finds the implicit references to the <paramref name="registered"/> entities, and sets the JSON kinds. No database query.</summary>
    public abstract void CheckModel(IServiceProvider services, List<string> errors, IReadOnlyList<AdminEntity> registered);

    /// <summary>
    /// The CLR types of the EF concurrency tokens of the entity, in model order: the same list that the
    /// write path checks (<c>Expect</c>). Null when the context cannot be created or does not map the
    /// entity (<see cref="CheckModel"/> reports these errors).
    /// </summary>
    public abstract IReadOnlyList<Type>? ConcurrencyTokenTypes(IServiceProvider services);

    /// <summary>
    /// The CLR properties that the EF model of the context maps (the properties, navigations and complex properties of
    /// every entity type, owned types too), compared by their metadata token. Null when the context cannot be created.
    /// No database query.
    /// </summary>
    public abstract IReadOnlySet<System.Reflection.MemberInfo>? MappedProperties(IServiceProvider services);

    /// <summary>One page of rows. The query was checked by the service.</summary>
    public abstract Task<AdminEntityPage> QueryAsync(IServiceProvider services, AdminEntityQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The row with the key, or null. <paramref name="sensitive"/>: load the values of sensitive
    /// members. <paramref name="hidden"/>: the references whose target the admin may not read (the
    /// key shows without its display text).
    /// </summary>
    public abstract Task<AdminEntityRecord?> FindAsync(IServiceProvider services, string id, bool sensitive, CancellationToken cancellationToken, IReadOnlySet<AdminEntityReference>? hidden = null);

    /// <summary>The untracked rows of the read pipeline base (host query filters, <c>e.Query</c>, not soft-deleted) in <paramref name="context"/>, a context of <see cref="ContextType"/>.</summary>
    public abstract IQueryable ReadableRows(DbContext context);

    /// <summary>The references of <paramref name="members"/> whose target is a registered entity (each once).</summary>
    public static IEnumerable<AdminEntityReference> RegisteredReferences(IEnumerable<AdminEntityMember> members) =>
        members.Select(m => m.Reference).OfType<AdminEntityReference>().Where(r => r.Target is not null).Distinct();

    /// <summary>
    /// Creates a row from the values (checked by the service) and audits it with the audit log of
    /// <paramref name="services"/> (attempted, then the result).
    /// </summary>
    public abstract Task<AdminEntityWriteResult> CreateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// Changes a row: the scope guard first (the row is found through the base scope and is not
    /// deleted), then the concurrency token, the setters, the row checks and the save. Audited.
    /// </summary>
    public abstract Task<AdminEntityWriteResult> UpdateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken);

    /// <summary>Deletes a row (or sets its soft-delete member) after the scope guard. Audited.</summary>
    public abstract Task<AdminEntityWriteResult> DeleteAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// Clears the soft-delete member of a deleted row (<see cref="CanRestore"/>). The scope guard
    /// finds the row without the named host filter, inside the base scope, and deleted. Audited as
    /// <c>entities.&lt;key&gt;.restore</c> with the row title.
    /// </summary>
    public abstract Task<AdminEntityWriteResult> RestoreAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// The scope guard of an action target: true when the read pipeline base (query filters, base scope, not deleted)
    /// has the row. With <paramref name="deleted"/> (<see cref="CanRestore"/> only): a deleted row in the base scope.
    /// </summary>
    public abstract Task<bool> ExistsAsync(IServiceProvider services, string id, CancellationToken cancellationToken, bool deleted = false);

    /// <summary>
    /// The prepare step of <see cref="CreateAsync"/> without the save and the audit: the values on a new row and
    /// validation step 5. Success (with no ID) when the row could be saved. A handler entity returns success and the
    /// handler is not called.
    /// </summary>
    public abstract Task<AdminEntityWriteResult> PreviewCreateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// The scope guard and the prepare step of <see cref="UpdateAsync"/> without the save and the audit. A handler
    /// entity runs only the untracked scope guard of the handler path; the handler is not called.
    /// </summary>
    public abstract Task<AdminEntityWriteResult> PreviewUpdateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// The facts of the EF model that a write channel outside the form needs (the field paths, the foreign keys, the
    /// query filters, the base scope expression, the dependents of a delete), read once without a database query.
    /// Null when the context cannot be created or does not map the entity.
    /// </summary>
    public abstract AdminEntityWriteModel? WriteModel(IServiceProvider services);

    /// <summary>
    /// The expression of the base scope (<c>e.Query</c>) applied to the set of the context of <paramref name="services"/>,
    /// or null without a base scope. No query runs.
    /// </summary>
    public abstract System.Linq.Expressions.Expression? ScopeExpression(IServiceProvider services);

    /// <summary>
    /// The values of <see cref="ExportColumns"/> of at most <paramref name="take"/> rows, through the
    /// same pipeline as the list (search, filters, sort) without paging. The context lives until the
    /// enumeration ends.
    /// </summary>
    public abstract IAsyncEnumerable<IReadOnlyList<object?>> ExportAsync(IServiceProvider services, AdminEntityQuery query, int take, CancellationToken cancellationToken);

    /// <summary>One page of the choices of the reference picker of <paramref name="field"/> (a field with a reference) for the text, or for null all rows.</summary>
    public abstract Task<AdminPickerPage> SearchReferenceAsync(IServiceProvider services, AdminEntityMember field, string? text, int skip, int take, CancellationToken cancellationToken);

    /// <summary>
    /// A reference to this entity for a foreign key whose key has the type <paramref name="keyType"/>,
    /// with the title as display and search text; null without a title. Used by the implicit discovery.
    /// </summary>
    public abstract AdminEntityReference? ReferenceFromTitle(Type keyType);
}

/// <summary>A child collection of an entity, shown read-only on the detail page.</summary>
internal abstract class AdminEntityChildSet(string key, string label)
{
    /// <summary>The most rows that the detail page shows.</summary>
    public const int Limit = 200;

    public string Key { get; } = key;

    public string Label { get; set; } = label;

    public List<AdminEntityMember> Columns { get; } = [];

    public abstract Type ChildType { get; }

    /// <summary>The name of the collection navigation.</summary>
    public abstract string Navigation { get; }

    /// <summary>The rows of the child collection of the one row of <paramref name="one"/> (an <c>IQueryable&lt;TEntity&gt;</c>).</summary>
    public abstract Task<AdminEntityChildRows> LoadAsync(IQueryable one, IModel model, CancellationToken cancellationToken);
}
