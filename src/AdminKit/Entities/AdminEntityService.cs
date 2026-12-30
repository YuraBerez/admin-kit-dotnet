using AdminKit.Components;
using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.Entities;

/// <summary>How <see cref="IAdminEntityService.FindAsync(AdminEntity, string, AdminSensitiveRead, CancellationToken)"/> reads sensitive members.</summary>
// No member is 0, so default(AdminSensitiveRead) is an undefined value that FindAsync rejects (fail closed).
internal enum AdminSensitiveRead
{
    /// <summary>The rule of the UI: the values load only for an admin with <c>entities.&lt;key&gt;.update</c> on an entity with Update.</summary>
    AsUi = 1,

    /// <summary>Every sensitive member is <see cref="AdminEntityValues.Masked"/>.</summary>
    Never = 2,
}

/// <summary>The only path from the entity pages to the host data. Every method checks its permission first.</summary>
internal interface IAdminEntityService
{
    /// <summary>One page of rows. Needs <c>entities.&lt;key&gt;.read</c>.</summary>
    /// <exception cref="ArgumentException">The query breaks a rule (before any permission check or database call).</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityPage> SearchAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// The row with the key, or null when the base scope does not have it. Needs
    /// <c>entities.&lt;key&gt;.read</c>. Sensitive values are loaded only for an admin with
    /// <c>entities.&lt;key&gt;.update</c>; else they are <see cref="AdminEntityValues.Masked"/>.
    /// </summary>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The row with the key, or null when the base scope does not have it. Needs
    /// <c>entities.&lt;key&gt;.read</c>. <paramref name="sensitiveRead"/> <see cref="AdminSensitiveRead.AsUi"/>
    /// is the rule of the other overload; <see cref="AdminSensitiveRead.Never"/> masks every sensitive
    /// member and does not check <c>.update</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sensitiveRead"/> is not a defined value (before any check).</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, AdminSensitiveRead sensitiveRead, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a row. Needs <c>entities.&lt;key&gt;.read</c> and <c>.create</c> (checked on the
    /// database path). Audited as <c>entities.&lt;key&gt;.create</c> with the set field keys.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="values">The values by field key (fields that the form can write on create), typed for their kind; null clears a value.</param>
    /// <param name="reason">The optional reason of the admin.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result. A field check (steps 1 to 4) gives <see cref="AdminEntityWriteStatus.Invalid"/> before any permission check or audit entry.</returns>
    /// <exception cref="ArgumentException">A key is not a writable field, a value has the wrong type, or the reason is too long.</exception>
    /// <exception cref="InvalidOperationException">The entity does not enable Create.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not create rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityWriteResult> CreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the fields of the row that the form loaded. Needs <c>entities.&lt;key&gt;.read</c> and
    /// <c>.update</c> (database path). Audited as <c>entities.&lt;key&gt;.update</c> with the changed
    /// field keys. The scope guard gives <see cref="AdminEntityWriteStatus.NotFound"/> for a row
    /// outside the base scope or deleted; a changed concurrency token gives <see cref="AdminEntityWriteStatus.Conflict"/>.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="id">The key of the row as invariant text.</param>
    /// <param name="changes">Only the changed fields, by key, typed for their kind.</param>
    /// <param name="version">The concurrency token values that the form loaded (<see cref="AdminEntityRecord.Version"/>), or null.</param>
    /// <param name="reason">The optional reason of the admin.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException">No change, a key that is not a writable field, a value of the wrong type, a bad ID or reason.</exception>
    /// <exception cref="InvalidOperationException">The entity does not enable Update.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not update rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityWriteResult> UpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a row, or sets its soft-delete member. Needs <c>entities.&lt;key&gt;.read</c> and
    /// <c>.delete</c> (database path). Audited as <c>entities.&lt;key&gt;.delete</c> with the row
    /// title only. A row that another row refers to gives <see cref="AdminEntityWriteStatus.InUse"/>.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="id">The key of the row as invariant text.</param>
    /// <param name="reason">The reason of the admin (required).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException">A bad ID, or no reason.</exception>
    /// <exception cref="InvalidOperationException">The entity does not enable Delete.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not delete rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityWriteResult> DeleteAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores a soft-deleted row (<see cref="AdminEntity.CanRestore"/>). Needs
    /// <c>entities.&lt;key&gt;.read</c> and <c>.delete</c> (database path). Audited as
    /// <c>entities.&lt;key&gt;.restore</c> with the row title. A row that is not deleted, or outside
    /// the base scope, gives <see cref="AdminEntityWriteStatus.NotFound"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A bad ID, or no reason.</exception>
    /// <exception cref="InvalidOperationException">The entity has no named soft-delete filter or no Delete operation.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not delete rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityWriteResult> RestoreAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// The scope guard of an action target: true when the row is in the base scope and not deleted.
    /// Needs <c>entities.&lt;key&gt;.read</c>.
    /// </summary>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<bool> InScopeAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The scope guard of a restore target: with <paramref name="deleted"/>, true when the row is deleted and in the
    /// base scope (<see cref="AdminEntity.CanRestore"/>). A deleted row needs <c>entities.&lt;key&gt;.read</c> and
    /// <c>.delete</c>, as the list of deleted rows. Without <paramref name="deleted"/> it is the other overload.
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="deleted"/> for an entity that cannot restore rows.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity, or may not delete rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<bool> InScopeAsync(AdminEntity entity, string id, bool deleted, CancellationToken cancellationToken = default);

    /// <summary>
    /// The checks of <see cref="CreateAsync"/> without the save and the audit: the same input checks, permissions and
    /// prepare step (the values on a new row and validation step 5). Success (with no ID) when the create would
    /// reach the save. For an entity with a handler, the handler is not called.
    /// </summary>
    /// <exception cref="ArgumentException">As <see cref="CreateAsync"/>.</exception>
    /// <exception cref="InvalidOperationException">The entity does not enable Create.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not create rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityWriteResult> PreviewCreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// The checks of <see cref="UpdateAsync"/> without the save and the audit: the same input checks, permissions,
    /// scope guard, concurrency token check and prepare step. Success when the update would reach the save. For an
    /// entity with a handler, only the scope guard runs; the handler is not called.
    /// </summary>
    /// <exception cref="ArgumentException">As <see cref="UpdateAsync"/>.</exception>
    /// <exception cref="InvalidOperationException">The entity does not enable Update.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not update rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminEntityWriteResult> PreviewUpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks the query and the permissions <c>entities.&lt;key&gt;.read</c> and <c>.export</c> (and
    /// <c>.delete</c> for the deleted rows) on the database path, and returns a single-use ticket of
    /// the export endpoint for the session of the admin (60 seconds). The ticket holds the query, so
    /// no filter value or search text goes in the URL. Not audited: the export is.
    /// </summary>
    /// <exception cref="ArgumentException">The query breaks a rule.</exception>
    /// <exception cref="InvalidOperationException">The entity does not enable Export.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not export (export is sensitive by default: it needs a session with two-factor sign-in).</exception>
    Task<string> PrepareExportAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks the permissions again (database path), then writes the CSV of the query to
    /// <paramref name="output"/>: the export columns (never a sensitive member), all pages, at most
    /// <see cref="AdminEntity.ExportMaxRows"/> rows, within <see cref="AdminEntity.ExportTimeout"/>.
    /// Audited as <c>entities.&lt;key&gt;.export</c> with the row count, the column keys and the
    /// filter keys (no value, no search text). <paramref name="starting"/> runs after the checks and
    /// before the first byte.
    /// </summary>
    /// <exception cref="AdminForbiddenException">The admin may not export.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not end in time.</exception>
    Task<AdminEntityExportResult> ExportAsync(AdminEntity entity, AdminEntityQuery query, Stream output, Action? starting, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of the choices of the reference picker of a field: the target rows whose search text
    /// contains <paramref name="text"/> (all rows for blank text), in display order,
    /// <paramref name="take"/> rows after <paramref name="skip"/>. Needs <c>entities.&lt;key&gt;.read</c> and <c>.create</c> or <c>.update</c>
    /// (the picker is a part of the form), and <c>entities.&lt;target&gt;.read</c> when the target is
    /// a registered entity. Not audited.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="field">The key of a field with a reference that the form can write.</param>
    /// <param name="text">The search text (at most 200 characters), or null.</param>
    /// <param name="skip">The rows to skip, 0 or more.</param>
    /// <param name="take">The rows of the page, 1 to <see cref="AdminEntityReference.MaxPageSize"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    /// <exception cref="ArgumentException">The field has no reference or cannot be written, or the text is too long.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity, or may not create or update rows.</exception>
    /// <exception cref="AdminEntityException">The database call failed or did not answer in time.</exception>
    Task<AdminPickerPage> SearchReferenceAsync(AdminEntity entity, string field, string? text, int skip = 0, int take = AdminEntityReference.DefaultPageSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// The options of a select member (a field with <c>.Option</c> or <c>.Options</c>, or a column with its key); empty
    /// for another member. Needs <c>entities.&lt;key&gt;.read</c>. A source runs in a new scope with the entity timeout.
    /// </summary>
    /// <exception cref="AdminForbiddenException">The admin may not read the entity.</exception>
    /// <exception cref="AdminEntityException">The source failed or did not answer in time.</exception>
    Task<IReadOnlyList<AdminEntityChoice>> ChoicesAsync(AdminEntity entity, AdminEntityMember member, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs each read in a new DI scope (the host context of a Blazor circuit must not live as long as
/// the tab), with the admin context of the caller, a token linked to the caller's token and the
/// entity timeout. AdminKit stops waiting at the timeout even when the provider ignores the token.
/// A failure is logged with the entity key and the operation; the message has no value and no search text.
/// <para>
/// A write checks its input first (keys, types, the field rules: a failed rule returns Invalid
/// with no permission check and no audit entry), then the permissions in a short unit of work (the
/// database path, not the cache), then runs the write of the runtime in one child scope, which
/// audits it and applies the scope guard.
/// </para>
/// </summary>
internal sealed partial class AdminEntityService(
    IAdminAuthorization authorization,
    IAdminUnitOfWork unitOfWork,
    AdminEntityValues entityValues,
    AdminContext context,
    IServiceScopeFactory scopes,
    TimeProvider time,
    AdminEntityExportTickets tickets,
    ILogger<AdminEntityService> logger) : IAdminEntityService
{
    /// <summary>The highest page index (offset paging over a very deep page is not useful).</summary>
    public const int MaxPageIndex = 100_000;

    private static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(5);

    public async Task<AdminEntityPage> SearchAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        Check(entity, query);
        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        if (query.Deleted)
        {
            // The deleted rows show to an admin who can restore them.
            await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Delete), cancellationToken).ConfigureAwait(false);
        }

        var scoped = new AdminEntityQuery
        {
            Search = query.Search,
            Filters = query.Filters,
            SortBy = query.SortBy,
            SortDescending = query.SortDescending,
            PageIndex = query.PageIndex,
            PageSize = query.PageSize,
            Deleted = query.Deleted,
            KeyOrder = query.KeyOrder,
            HiddenReferences = await HiddenAsync(entity.Columns, cancellationToken).ConfigureAwait(false),
        };
        return await CallAsync(entity, "search", (services, ct) => entity.QueryAsync(services, scoped, ct), cancellationToken).ConfigureAwait(false);
    }

    public Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default) =>
        FindAsync(entity, id, AdminSensitiveRead.AsUi, cancellationToken);

    public async Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, AdminSensitiveRead sensitiveRead, CancellationToken cancellationToken = default)
    {
        if (sensitiveRead is not (AdminSensitiveRead.AsUi or AdminSensitiveRead.Never))
        {
            throw new ArgumentOutOfRangeException(nameof(sensitiveRead), sensitiveRead, "Not a defined AdminSensitiveRead value.");
        }

        ArgumentNullException.ThrowIfNull(entity);
        if (id is not { Length: > 0 and <= 200 })
        {
            return null;
        }

        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        var sensitive = sensitiveRead == AdminSensitiveRead.AsUi
            && entity.Has(AdminEntityOperations.Update)
            && await authorization.HasPermissionAsync(entity.Permission(AdminEntityVerbs.Update), cancellationToken).ConfigureAwait(false);
        var hidden = await HiddenAsync(entity.DetailMembers, cancellationToken).ConfigureAwait(false);
        return await CallAsync(entity, "find", (services, ct) => entity.FindAsync(services, id, sensitive, ct, hidden), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The references of the members whose registered target entity the admin may not read.</summary>
    private async Task<IReadOnlySet<AdminEntityReference>> HiddenAsync(IEnumerable<AdminEntityMember> members, CancellationToken cancellationToken)
    {
        var hidden = new HashSet<AdminEntityReference>();
        foreach (var reference in AdminEntity.RegisteredReferences(members))
        {
            if (!await authorization.HasPermissionAsync(reference.Target!.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false))
            {
                hidden.Add(reference);
            }
        }

        return hidden;
    }

    public async Task<AdminEntityWriteResult> CreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken = default)
    {
        var (write, invalid) = await BeforeCreateAsync(entity, values, reason, cancellationToken).ConfigureAwait(false);
        return invalid ?? await CallAsync(entity, "create", (services, ct) => entity.CreateAsync(services, write!, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminEntityWriteResult> PreviewCreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken = default)
    {
        var (write, invalid) = await BeforeCreateAsync(entity, values, reason, cancellationToken).ConfigureAwait(false);
        return invalid ?? await CallAsync(entity, "create", (services, ct) => entity.PreviewCreateAsync(services, write!, ct), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The steps of a create before the runtime (the commit and the preview): input, field rules, permissions.</summary>
    private async Task<(AdminEntityWrite? Write, AdminEntityWriteResult? Invalid)> BeforeCreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(values);
        RequireOperation(entity, AdminEntityOperations.Create);
        var trimmed = CheckReason(reason, required: false);
        var copy = CheckValues(entity, values, create: true);
        if (Invalid(entity, copy, create: true) is { } invalid)
        {
            return (null, invalid);
        }

        await EnsureAsync(entity, AdminEntityVerbs.Create, cancellationToken).ConfigureAwait(false);
        if (await NotOptionsAsync(entity, copy, cancellationToken).ConfigureAwait(false) is { } notOption)
        {
            return (null, notOption);
        }

        return (new AdminEntityWrite(null, copy, null, trimmed), null);
    }

    public async Task<AdminEntityWriteResult> UpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken = default)
    {
        var (write, invalid) = await BeforeUpdateAsync(entity, id, changes, version, reason, cancellationToken).ConfigureAwait(false);
        return invalid ?? await CallAsync(entity, "update", (services, ct) => entity.UpdateAsync(services, write!, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminEntityWriteResult> PreviewUpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken = default)
    {
        var (write, invalid) = await BeforeUpdateAsync(entity, id, changes, version, reason, cancellationToken).ConfigureAwait(false);
        return invalid ?? await CallAsync(entity, "update", (services, ct) => entity.PreviewUpdateAsync(services, write!, ct), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The steps of an update before the runtime (the commit and the preview): input, field rules, permissions.</summary>
    private async Task<(AdminEntityWrite? Write, AdminEntityWriteResult? Invalid)> BeforeUpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(changes);
        RequireOperation(entity, AdminEntityOperations.Update);
        CheckId(id);
        if (changes.Count == 0)
        {
            throw new ArgumentException("No field changed.", nameof(changes));
        }

        var trimmed = CheckReason(reason, required: false);
        var copy = CheckValues(entity, changes, create: false);
        if (Invalid(entity, copy, create: false) is { } invalid)
        {
            return (null, invalid);
        }

        await EnsureAsync(entity, AdminEntityVerbs.Update, cancellationToken).ConfigureAwait(false);
        if (await NotOptionsAsync(entity, copy, cancellationToken).ConfigureAwait(false) is { } notOption)
        {
            return (null, notOption);
        }

        return (new AdminEntityWrite(id, copy, version is null ? null : [.. version], trimmed), null);
    }

    public async Task<AdminEntityWriteResult> DeleteAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        RequireOperation(entity, AdminEntityOperations.Delete);
        CheckId(id);
        var trimmed = CheckReason(reason, required: true);
        await EnsureAsync(entity, AdminEntityVerbs.Delete, cancellationToken).ConfigureAwait(false);
        var write = new AdminEntityWrite(id, new Dictionary<string, object?>(StringComparer.Ordinal), null, trimmed);
        return await CallAsync(entity, "delete", (services, ct) => entity.DeleteAsync(services, write, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminEntityWriteResult> RestoreAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (!entity.CanRestore)
        {
            throw new InvalidOperationException($"The entity '{entity.Key}' cannot restore rows: it needs a soft delete with a named query filter and the Delete operation.");
        }

        CheckId(id);
        var trimmed = CheckReason(reason, required: true);
        await EnsureAsync(entity, AdminEntityVerbs.Delete, cancellationToken).ConfigureAwait(false);
        var write = new AdminEntityWrite(id, new Dictionary<string, object?>(StringComparer.Ordinal), null, trimmed);
        return await CallAsync(entity, "restore", (services, ct) => entity.RestoreAsync(services, write, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> InScopeAsync(AdminEntity entity, string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (id is not { Length: > 0 and <= 200 })
        {
            return false;
        }

        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await CallAsync(entity, "find", (services, ct) => entity.ExistsAsync(services, id, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> InScopeAsync(AdminEntity entity, string id, bool deleted, CancellationToken cancellationToken = default)
    {
        if (!deleted)
        {
            return await InScopeAsync(entity, id, cancellationToken).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(entity);
        if (!entity.CanRestore)
        {
            throw new InvalidOperationException($"The entity '{entity.Key}' has no deleted rows to check: it cannot restore rows.");
        }

        if (id is not { Length: > 0 and <= 200 })
        {
            return false;
        }

        // The deleted rows show to an admin who can restore them (as SearchAsync).
        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Delete), cancellationToken).ConfigureAwait(false);
        return await CallAsync(entity, "find", (services, ct) => entity.ExistsAsync(services, id, ct, deleted: true), cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> PrepareExportAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        RequireOperation(entity, AdminEntityOperations.Export);
        Check(entity, query);
        await EnsureExportAsync(entity, query, cancellationToken).ConfigureAwait(false);
        return tickets.Create(entity.Key, context.User, query)
            ?? throw new AdminForbiddenException(entity.Permission(AdminEntityVerbs.Export), AdminForbiddenReason.NotSignedIn);
    }

    public async Task<AdminEntityExportResult> ExportAsync(AdminEntity entity, AdminEntityQuery query, Stream output, Action? starting, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(output);
        RequireOperation(entity, AdminEntityOperations.Export);
        Check(entity, query);
        await EnsureExportAsync(entity, query, cancellationToken).ConfigureAwait(false);

        // As on the list: a reference whose target entity the admin may not read has no display text.
        query = new AdminEntityQuery
        {
            Search = query.Search,
            Filters = query.Filters,
            SortBy = query.SortBy,
            SortDescending = query.SortDescending,
            Deleted = query.Deleted,
            HiddenReferences = await HiddenAsync(entity.ExportColumns, cancellationToken).ConfigureAwait(false),
        };
        var columns = entity.ExportColumns;
        var header = columns.Select(c => entityValues.Label(entity, c.Label)).ToList();
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminContext>().CopyFrom(context);
        using var timeout = new CancellationTokenSource(entity.ExportTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await scope.ServiceProvider.GetRequiredService<IAdminAuditLog>().WriteAroundAsync(
                new AdminAuditEntry(entity.Permission(AdminEntityVerbs.Export), AdminEntityAudit.TargetType(entity), null),
                ct =>
                {
                    starting?.Invoke();
                    return AdminEntityCsv.WriteAsync(output, header, columns, ChipLabels(entity, columns, entity.ExportAsync(scope.ServiceProvider, query, entity.ExportMaxRows + 1, ct)), entity.ExportMaxRows, ct);
                },
                r => AdminAuditResult.Succeeded(AdminEntityCsv.AuditShape(entity, query, r)),
                linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            LogTimeout(logger, entity.Key, "export", entity.ExportTimeout);
            throw new AdminEntityException(entity.Key, "export", timedOut: true, ex);
        }
        catch (Exception ex) when (ex is not AdminForbiddenException && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            LogFailed(logger, entity.Key, "export", ex);
            throw new AdminEntityException(entity.Key, "export", timedOut: false, ex);
        }
    }

    /// <summary>The rows of an export with the label of each mapped chip as plain text in place of its value (the other values stay).</summary>
    private IAsyncEnumerable<IReadOnlyList<object?>> ChipLabels(AdminEntity entity, IReadOnlyList<AdminEntityMember> columns, IAsyncEnumerable<IReadOnlyList<object?>> rows)
    {
        return columns.Any(c => c.Chips is { Map.Count: > 0 }) ? Map(rows) : rows;

        async IAsyncEnumerable<IReadOnlyList<object?>> Map(IAsyncEnumerable<IReadOnlyList<object?>> source)
        {
            await foreach (var row in source.ConfigureAwait(false))
            {
                var copy = row.ToArray();
                for (var i = 0; i < copy.Length && i < columns.Count; i++)
                {
                    if (columns[i].Chips?.Find(copy[i]) is { Label: { } label })
                    {
                        copy[i] = entityValues.Label(entity, label);
                    }
                }

                yield return copy;
            }
        }
    }

    public async Task<AdminPickerPage> SearchReferenceAsync(AdminEntity entity, string field, string? text, int skip = 0, int take = AdminEntityReference.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, AdminEntityReference.MaxPageSize);
        if (entity.Field(field) is not { Reference: not null } member || !(member.CanWrite(create: true) && entity.Has(AdminEntityOperations.Create) || member.CanWrite(create: false) && entity.Has(AdminEntityOperations.Update)))
        {
            throw new ArgumentException($"'{field}' is not a reference field that the form can write.", nameof(field));
        }

        var search = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (search is { Length: > AdminEntityQuery.MaxSearchLength })
        {
            throw new ArgumentException($"The search text must be at most {AdminEntityQuery.MaxSearchLength} characters.", nameof(text));
        }

        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        var verbs = new[] { (AdminEntityOperations.Create, AdminEntityVerbs.Create), (AdminEntityOperations.Update, AdminEntityVerbs.Update) }
            .Where(v => entity.Has(v.Item1)).Select(v => v.Item2).ToList();
        var allowed = false;
        foreach (var verb in verbs)
        {
            allowed = allowed || await authorization.HasPermissionAsync(entity.Permission(verb), cancellationToken).ConfigureAwait(false);
        }

        if (!allowed)
        {
            // Throws with the reason (missing permission or no two-factor session).
            await authorization.EnsurePermissionAsync(entity.Permission(verbs[^1]), cancellationToken).ConfigureAwait(false);
        }

        // A registered target: the picker shows its rows, so the admin needs its read permission too.
        if (member.Reference.Target is { } target)
        {
            await authorization.EnsurePermissionAsync(target.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        }

        return await CallAsync(entity, "reference", (services, ct) => entity.SearchReferenceAsync(services, member, search, skip, take, ct), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The longest reason of a write.</summary>
    public const int MaxReasonLength = 1000;

    /// <summary>The permissions of an export, on the database path: read, export, and delete for the deleted rows.</summary>
    private Task<bool> EnsureExportAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            async ct =>
            {
                await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), ct).ConfigureAwait(false);
                await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Export), ct).ConfigureAwait(false);
                if (query.Deleted)
                {
                    await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Delete), ct).ConfigureAwait(false);
                }

                return true;
            },
            cancellationToken);

    private static void RequireOperation(AdminEntity entity, AdminEntityOperations operation)
    {
        if (!entity.Has(operation))
        {
            throw new InvalidOperationException($"The entity '{entity.Key}' does not enable {operation}.");
        }
    }

    private static void CheckId(string id)
    {
        if (id is not { Length: > 0 and <= 200 })
        {
            throw new ArgumentException("The ID must be 1 to 200 characters.", nameof(id));
        }
    }

    private static string? CheckReason(string? reason, bool required)
    {
        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null && required)
        {
            throw new ArgumentException("The reason is required.", nameof(reason));
        }

        if (trimmed is { Length: > MaxReasonLength })
        {
            throw new ArgumentException($"The reason must be at most {MaxReasonLength} characters.", nameof(reason));
        }

        return trimmed;
    }

    /// <summary>
    /// The allowlist: every key is a field that the form can write (no mass assignment), and every
    /// value has the type of its field. On create every writable required field must be there.
    /// The message names the key, never the value.
    /// </summary>
    internal static Dictionary<string, object?> CheckValues(AdminEntity entity, IReadOnlyDictionary<string, object?> values, bool create)
    {
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (entity.Field(key) is not { } field || !field.CanWrite(create))
            {
                throw new ArgumentException($"'{key}' is not a field that the form can write.", nameof(values));
            }

            if (value is not null && !field.Underlying.IsInstanceOfType(value))
            {
                throw new ArgumentException($"The value of '{key}' does not have the type {field.Underlying.Name}.", nameof(values));
            }

            copy[key] = value;
        }

        return copy;
    }

    /// <summary>Validation steps 2 to 4 of every value; on create also the required fields that are missing. Null when valid.</summary>
    private AdminEntityWriteResult? Invalid(AdminEntity entity, Dictionary<string, object?> copy, bool create)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        var fields = create ? entity.WritableFields(create: true) : entity.Fields.Where(f => copy.ContainsKey(f.Key));
        foreach (var field in fields)
        {
            if (entityValues.Check(entity, field, copy.GetValueOrDefault(field.Key), out var code) is { } error)
            {
                errors[field.Key] = error;
                codes[field.Key] = code ?? AdminEntityErrorCodes.NotValid;
            }
        }

        return errors.Count == 0 ? null : AdminEntityWriteResult.Invalid(errors, codes);
    }

    /// <summary>
    /// Validation step 4b, after the permission check (a source is host code): each value of a select field that is
    /// not null must be one of its options. Null when every value is an option.
    /// </summary>
    private async Task<AdminEntityWriteResult?> NotOptionsAsync(AdminEntity entity, Dictionary<string, object?> copy, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in copy)
        {
            if (value is null || entity.Field(key) is not { Select: { } select } field)
            {
                continue;
            }

            var choices = select.Known ?? await CallAsync(entity, "options", (services, ct) => select.LoadAsync(services, ct), cancellationToken).ConfigureAwait(false);
            if (!AdminEntitySelect.Contains(choices, value))
            {
                errors[field.Key] = entityValues.Message(entity, "EntityFieldNotOption");
                codes[field.Key] = AdminEntityErrorCodes.NotAnOption;
            }
        }

        return errors.Count == 0 ? null : AdminEntityWriteResult.Invalid(errors, codes);
    }

    public async Task<IReadOnlyList<AdminEntityChoice>> ChoicesAsync(AdminEntity entity, AdminEntityMember member, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(member);
        if (member.Select is not { } select)
        {
            return [];
        }

        await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        return select.Known ?? await CallAsync(entity, "options", (services, ct) => select.LoadAsync(services, ct), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The permission check of a write: a short unit, so it reads the database and not the cache (a revoke after the page rendered denies the write).</summary>
    private Task<bool> EnsureAsync(AdminEntity entity, string verb, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            async ct =>
            {
                await authorization.EnsurePermissionAsync(entity.Permission(AdminEntityVerbs.Read), ct).ConfigureAwait(false);
                await authorization.EnsurePermissionAsync(entity.Permission(verb), ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>The query rules: page and size, search length, and filters and a sort on registered columns with values of their type.</summary>
    internal static void Check(AdminEntity entity, AdminEntityQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Deleted && !entity.CanRestore)
        {
            throw new ArgumentException($"The entity '{entity.Key}' does not show deleted rows.", nameof(query));
        }

        if (query.PageIndex is < 0 or > MaxPageIndex)
        {
            throw new ArgumentException($"PageIndex must be 0 to {MaxPageIndex}.", nameof(query));
        }

        if (query.PageSize is < 1 or > AdminEntityQuery.MaxPageSize)
        {
            throw new ArgumentException($"PageSize must be 1 to {AdminEntityQuery.MaxPageSize}.", nameof(query));
        }

        if (query.Search is { } search && (string.IsNullOrWhiteSpace(search) || search.Length > AdminEntityQuery.MaxSearchLength))
        {
            throw new ArgumentException($"Search must have 1 to {AdminEntityQuery.MaxSearchLength} characters.", nameof(query));
        }

        if (query.KeyOrder && query.SortBy is not null)
        {
            throw new ArgumentException("KeyOrder and SortBy cannot be used together.", nameof(query));
        }

        if (query.SortBy is { } sort && entity.Column(sort) is not { Sortable: true })
        {
            throw new ArgumentException($"The column '{sort}' cannot sort.", nameof(query));
        }

        foreach (var (key, filter) in query.Filters)
        {
            if (entity.Column(key) is not { FilterKind: { } kind } column)
            {
                throw new ArgumentException($"The column '{key}' has no filter.", nameof(query));
            }

            var ok = kind == AdminFilterKind.Range
                ? (filter.Min is not null || filter.Max is not null) && Fits(column, filter.Min) && Fits(column, filter.Max) && filter.Value is null
                : filter.Value is not null && Fits(column, filter.Value) && filter.Min is null && filter.Max is null
                    && (filter.Value is not string text || (!string.IsNullOrWhiteSpace(text) && text.Length <= AdminEntityQuery.MaxSearchLength));
            if (!ok)
            {
                throw new ArgumentException($"The filter of the column '{key}' has a value that does not fit the column.", nameof(query));
            }
        }
    }

    private static bool Fits(AdminEntityMember column, object? value) => value is null || value.GetType() == column.Underlying;

    private async Task<T> CallAsync<T>(AdminEntity entity, string operation, Func<IServiceProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        Task<T>? task = null;
        using var timeout = new CancellationTokenSource(entity.Timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            scope.ServiceProvider.GetRequiredService<AdminContext>().CopyFrom(context);
            task = call(scope.ServiceProvider, linked.Token);
            return await task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            LogTimeout(logger, entity.Key, operation, entity.Timeout);
            throw new AdminEntityException(entity.Key, operation, timedOut: true, ex);
        }
        catch (Exception ex) when (ex is not AdminForbiddenException && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            LogFailed(logger, entity.Key, operation, ex);
            throw new AdminEntityException(entity.Key, operation, timedOut: false, ex);
        }
        finally
        {
            if (task is null || task.IsCompleted)
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                // The query did not stop yet: its scope (and context) lives until the call ends.
                _ = DisposeWhenDoneAsync(task, scope);
            }
        }
    }

    private async Task DisposeWhenDoneAsync(Task call, AsyncServiceScope scope)
    {
        try
        {
            using var grace = new CancellationTokenSource();
            var delay = Task.Delay(CancellationGrace, time, grace.Token);
            await Task.WhenAny(call, delay).ConfigureAwait(false);
            await grace.CancelAsync().ConfigureAwait(false);
            await call.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Already reported as a timeout; the late result is dropped.
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    // EF Core puts parameter values in an exception only with EnableSensitiveDataLogging, a host setting.
    [LoggerMessage(EventId = 130, Level = LogLevel.Error, Message = "The entity '{Entity}' failed in {Operation}.")]
    private static partial void LogFailed(ILogger logger, string entity, string operation, Exception exception);

    [LoggerMessage(EventId = 131, Level = LogLevel.Warning, Message = "The entity '{Entity}' did not answer {Operation} in {Timeout}.")]
    private static partial void LogTimeout(ILogger logger, string entity, string operation, TimeSpan timeout);
}
