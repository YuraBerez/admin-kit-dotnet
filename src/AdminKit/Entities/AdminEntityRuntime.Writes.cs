using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Entities;

/// <summary>
/// The EF write path (docs/plans/entity-crud.md, section 6.3). Each write runs in the child scope of
/// the service call, with the host context, so the host <c>SaveChanges</c> overrides and
/// interceptors run as usual. The audit uses <see cref="IAdminAuditLog.WriteAroundAsync{T}(AdminAuditEntry, Func{CancellationToken, Task{T}}, Func{T, AdminAuditResult}, CancellationToken)"/>:
/// the host context is not in the AdminKit transaction.
/// <para>
/// Scope guard: an update or a delete first loads the tracked row by key through the read pipeline
/// base (host query filters, <c>e.Query</c>, not soft-deleted). When it does not find the row, the
/// write returns not found before any setter, <c>Remove</c> or save: a key from the URL cannot
/// reach a row outside the scope.
/// </para>
/// </summary>
internal sealed partial class AdminEntity<TContext, TEntity>
{
    private AdminEntityMember? _titleMember;

    public override async Task<AdminEntityWriteResult> CreateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (HasHandler)
        {
            return await HandleAsync(services, write, AdminEntityVerbs.Create, cancellationToken).ConfigureAwait(false);
        }

        var (context, owned) = Required(services);
        using (owned)
        {
            var key = KeyOf(context);
            var entry = AdminEntityAudit.Entry(this, AdminEntityVerbs.Create, null, before: null, write.Reason);
            return await Audit(services).WriteAroundAsync(
                entry,
                async ct =>
                {
                    var (row, invalid) = PrepareCreate(services, write);
                    if (invalid is not null)
                    {
                        return invalid;
                    }

                    context.Add(row!);
                    if (await SaveAsync(services, context, delete: false, ct).ConfigureAwait(false) is { } failed)
                    {
                        return failed;
                    }

                    var id = IdText(context.Entry(row!).Property(key.Name).CurrentValue);
                    return AdminEntityWriteResult.Success(id, AdminEntityAudit.Shape(this, write.Values.Keys, m => m.Read(row!)));
                },
                r => AdminEntityAudit.Result(this, r),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public override Task<AdminEntityWriteResult> PreviewCreateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);

        // A handler is host code that writes: the preview never calls it.
        if (HasHandler)
        {
            return Task.FromResult(AdminEntityWriteResult.Success(null));
        }

        var (_, owned) = Required(services);
        using (owned)
        {
            // The same prepare step as the create; the row is never added to the context, so nothing can save it.
            var (_, invalid) = PrepareCreate(services, write);
            return Task.FromResult(invalid ?? AdminEntityWriteResult.Success(null));
        }
    }

    /// <summary>The prepare step of a create (the commit and the preview): a new row with the values, then validation step 5.</summary>
    private (TEntity? Row, AdminEntityWriteResult? Invalid) PrepareCreate(IServiceProvider services, AdminEntityWrite write)
    {
        var row = Activator.CreateInstance<TEntity>();
        Apply(row, write.Values);
        return Check(services, row) is { } invalid ? (null, invalid) : (row, null);
    }

    public override async Task<AdminEntityWriteResult> UpdateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (HasHandler)
        {
            return await HandleAsync(services, write, AdminEntityVerbs.Update, cancellationToken).ConfigureAwait(false);
        }

        var (context, owned) = Required(services);
        using (owned)
        {
            var row = await GuardAsync(context, write.Id, tracked: true, cancellationToken).ConfigureAwait(false);
            var before = row is null ? null : AdminEntityAudit.Shape(this, write.Values.Keys, m => m.Read(row));
            var entry = AdminEntityAudit.Entry(this, AdminEntityVerbs.Update, write.Id, before, write.Reason);
            return await Audit(services).WriteAroundAsync(
                entry,
                async ct =>
                {
                    if (PrepareUpdate(services, context, row, write) is { } refused)
                    {
                        return refused;
                    }

                    if (await SaveAsync(services, context, delete: false, ct).ConfigureAwait(false) is { } failed)
                    {
                        return failed;
                    }

                    return AdminEntityWriteResult.Success(write.Id, AdminEntityAudit.Shape(this, write.Values.Keys, m => m.Read(row!)));
                },
                r => AdminEntityAudit.Result(this, r),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task<AdminEntityWriteResult> PreviewUpdateAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        var (context, owned) = Required(services);
        using (owned)
        {
            if (HasHandler)
            {
                // The scope guard of the handler path (untracked); the handler is never called in a preview.
                return await GuardAsync(context, write.Id, tracked: false, cancellationToken).ConfigureAwait(false) is null
                    ? AdminEntityWriteResult.NotFound()
                    : AdminEntityWriteResult.Success(write.Id);
            }

            // The same guard and prepare step as the update. The context is not saved; the caller disposes its scope.
            var row = await GuardAsync(context, write.Id, tracked: true, cancellationToken).ConfigureAwait(false);
            return PrepareUpdate(services, context, row, write) ?? AdminEntityWriteResult.Success(write.Id);
        }
    }

    /// <summary>
    /// The prepare step of an update (the commit and the preview), after the scope guard: not found, the concurrency
    /// token (<see cref="Expect"/>), the setters and validation step 5. Null when the row can be saved.
    /// </summary>
    private AdminEntityWriteResult? PrepareUpdate(IServiceProvider services, TContext context, TEntity? row, AdminEntityWrite write)
    {
        if (row is null)
        {
            return AdminEntityWriteResult.NotFound();
        }

        if (!Expect(context, row, write.Version))
        {
            return AdminEntityWriteResult.Conflict();
        }

        Apply(row, write.Values);
        return Check(services, row);
    }

    public override async Task<AdminEntityWriteResult> DeleteAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (HasHandler)
        {
            return await HandleAsync(services, write, AdminEntityVerbs.Delete, cancellationToken).ConfigureAwait(false);
        }

        var (context, owned) = Required(services);
        using (owned)
        {
            var row = await GuardAsync(context, write.Id, tracked: true, cancellationToken).ConfigureAwait(false);
            var before = row is null ? null : AdminEntityAudit.Deleted(Title(row));
            var entry = AdminEntityAudit.Entry(this, AdminEntityVerbs.Delete, write.Id, before, write.Reason);
            return await Audit(services).WriteAroundAsync(
                entry,
                async ct =>
                {
                    if (row is null)
                    {
                        return AdminEntityWriteResult.NotFound();
                    }

                    if (!Expect(context, row, write.Version))
                    {
                        return AdminEntityWriteResult.Conflict();
                    }

                    if (SoftDelete is { } member)
                    {
                        member.Write(row, DeletedValue(member, services.GetRequiredService<TimeProvider>()));
                    }
                    else if (TracksRequiredDependent(context, row))
                    {
                        // EF throws on the remove of a row with a tracked required dependent (an Include in the base scope, an
                        // AutoInclude navigation): the row is in use, as the database says when the dependent is not tracked.
                        return AdminEntityWriteResult.InUse();
                    }
                    else
                    {
                        context.Remove(row);
                    }

                    return await SaveAsync(services, context, delete: true, ct).ConfigureAwait(false) ?? AdminEntityWriteResult.Success(write.Id);
                },
                r => AdminEntityAudit.Result(this, r),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task<AdminEntityWriteResult> RestoreAsync(IServiceProvider services, AdminEntityWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        var member = SoftDelete ?? throw new InvalidOperationException($"The entity '{Key}' has no soft delete.");
        var (context, owned) = Required(services);
        using (owned)
        {
            var row = await GuardAsync(context, write.Id, tracked: true, cancellationToken, deleted: true).ConfigureAwait(false);
            var before = row is null ? null : AdminEntityAudit.Deleted(Title(row));
            var entry = AdminEntityAudit.Entry(this, AdminEntityVerbs.Restore, write.Id, before, write.Reason);
            return await Audit(services).WriteAroundAsync(
                entry,
                async ct =>
                {
                    if (row is null)
                    {
                        return AdminEntityWriteResult.NotFound();
                    }

                    member.Write(row, member.Underlying == typeof(bool) ? false : null);
                    return await SaveAsync(services, context, delete: false, ct).ConfigureAwait(false) ?? AdminEntityWriteResult.Success(write.Id);
                },
                r => AdminEntityAudit.Result(this, r),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// True when the context tracks a dependent of <paramref name="row"/> through a required foreign key without a cascade
    /// (Restrict, NoAction, ClientSetNull, ClientNoAction): the remove of the row would sever it.
    /// </summary>
    private static bool TracksRequiredDependent(TContext context, TEntity row)
    {
        var principal = context.Entry(row);
        foreach (var key in principal.Metadata.GetReferencingForeignKeys())
        {
            if (key.IsOwnership || !key.IsRequired || key.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.ClientCascade)
            {
                continue;
            }

            var values = key.PrincipalKey.Properties.Select(p => principal.Property(p.Name).CurrentValue).ToArray();
            foreach (var entry in context.ChangeTracker.Entries())
            {
                if (entry.State != EntityState.Deleted && key.DeclaringEntityType.IsAssignableFrom(entry.Metadata)
                    && key.Properties.Select(p => entry.Property(p.Name).CurrentValue).SequenceEqual(values))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IAdminAuditLog Audit(IServiceProvider services) => services.GetRequiredService<IAdminAuditLog>();

    /// <summary>
    /// The scope guard: the row with the key through the read pipeline base (tracked for the EF path),
    /// or null. With <paramref name="deleted"/>: a deleted row (restore).
    /// </summary>
    private async Task<TEntity?> GuardAsync(TContext context, string? id, bool tracked, CancellationToken cancellationToken, bool deleted = false)
    {
        var key = KeyOf(context);
        if (ParseId(key.ClrType, id) is not { } value)
        {
            return null;
        }

        var row = await Rows(context, tracked, deleted).Where(KeyIs(key, value)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        // A second safety net: a row that the context does not track would save nothing.
        if (tracked && row is not null && context.Entry(row).State == EntityState.Detached)
        {
            context.Attach(row);
        }

        return row;
    }

    public override IReadOnlyList<Type>? ConcurrencyTokenTypes(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var scope = services.CreateScope();
        TContext? context;
        DbContext? owned;
        try
        {
            (context, owned) = Resolve(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }

        using (owned)
        {
            return context?.Model.FindEntityType(typeof(TEntity)) is null ? null : [.. Tokens(context).Select(p => p.ClrType)];
        }
    }

    /// <summary>The concurrency tokens of the EF model of the entity (for example <c>xmin</c> or a version column), in model order.</summary>
    private static List<IProperty> Tokens(DbContext context) =>
        context.Model.FindEntityType(typeof(TEntity))?.GetProperties().Where(p => p.IsConcurrencyToken).ToList() ?? [];

    /// <summary>
    /// Sets the token values that the form loaded as the original values, so the save checks them,
    /// and returns false when the loaded row already has other values. Without a version (or
    /// without a token) the last write wins.
    /// </summary>
    internal static bool Expect(TContext context, TEntity row, IReadOnlyList<object?>? version)
    {
        var tokens = Tokens(context);
        if (version is null || tokens.Count == 0)
        {
            return true;
        }

        if (version.Count != tokens.Count)
        {
            return false;
        }

        var entry = context.Entry(row);
        for (var i = 0; i < tokens.Count; i++)
        {
            var property = entry.Property(tokens[i].Name);
            if (!tokens[i].GetValueComparer().Equals(property.CurrentValue, version[i]))
            {
                return false;
            }

            property.OriginalValue = version[i];
        }

        return true;
    }

    private void Apply(TEntity row, IReadOnlyDictionary<string, object?> values)
    {
        foreach (var (key, value) in values)
        {
            (Field(key) ?? throw new InvalidOperationException($"'{key}' is not a field of the entity '{Key}'.")).Write(row, value);
        }
    }

    /// <summary>
    /// Validation step 5: the <c>e.Validate</c> callbacks and <see cref="IValidatableObject"/> on the
    /// row with the new values. Null when the row is valid.
    /// </summary>
    private AdminEntityWriteResult? Check(IServiceProvider services, TEntity row)
    {
        var validation = new AdminEntityValidation();
        foreach (var validate in _validators)
        {
            validate(row, validation);
        }

        if (row is IValidatableObject validatable)
        {
            foreach (var result in validatable.Validate(new ValidationContext(row)))
            {
                var member = result.MemberNames.FirstOrDefault();
                var field = member is null ? null : Fields.FirstOrDefault(f => f.Path is [var only] && only.Name == member) ?? Field(member);
                validation.Add(field?.Key ?? string.Empty, result.ErrorMessage is { Length: > 0 } message ? message : "EntityRowInvalid");
            }
        }

        if (validation.IsValid)
        {
            return null;
        }

        var values = services.GetRequiredService<AdminEntityValues>();
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, message) in validation.Errors)
        {
            var target = Field(key) is null ? string.Empty : key;
            var text = values.Message(this, message);
            errors[target] = errors.TryGetValue(target, out var earlier) ? earlier + " " + text : text;
            codes[target] = AdminEntityErrorCodes.Rule;
        }

        return AdminEntityWriteResult.Invalid(errors, codes);
    }

    /// <summary>
    /// Saves; maps a concurrency failure, a foreign key or restrict violation of a delete (in use), a
    /// unique violation, and a foreign key violation of a create or an update (a missing referenced row) to a result.
    /// </summary>
    private async Task<AdminEntityWriteResult?> SaveAsync(IServiceProvider services, TContext context, bool delete, CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return AdminEntityWriteResult.Conflict();
        }
        catch (DbUpdateException ex) when (delete && AdminDbErrors.Classify(ex, delete: true) == AdminDbError.InUse)
        {
            return AdminEntityWriteResult.InUse();
        }
        catch (DbUpdateException ex) when (AdminDbErrors.Classify(ex) == AdminDbError.Unique)
        {
            return AdminEntityWriteResult.Duplicate();
        }
        catch (DbUpdateException ex) when (!delete && AdminDbErrors.Classify(ex) == AdminDbError.ForeignKey)
        {
            // A create or an update that refers to a row that does not exist: an error of the row, audited as invalid.
            return AdminEntityWriteResult.Invalid(
                new Dictionary<string, string>(StringComparer.Ordinal) { [string.Empty] = services.GetRequiredService<AdminEntityValues>().Message(this, "EntityReferenceMissing") },
                new Dictionary<string, string>(StringComparer.Ordinal) { [string.Empty] = AdminEntityErrorCodes.ReferenceNotFound });
        }
    }

    /// <summary>The value that marks a row as deleted: true, or the UTC time of now (without a kind for a <c>timestamp without time zone</c> column).</summary>
    internal static object DeletedValue(AdminEntityMember member, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(time);
        var now = time.GetUtcNow();
        if (member.Underlying == typeof(bool))
        {
            return true;
        }

        if (member.Underlying == typeof(DateTimeOffset))
        {
            return now;
        }

        return DateTime.SpecifyKind(now.UtcDateTime, member.LocalTimestamp ? DateTimeKind.Unspecified : DateTimeKind.Utc);
    }

    private string? Title(TEntity row)
    {
        if (_title is null)
        {
            return null;
        }

        _titleMember ??= new AdminEntityMember("title", "Title", _title, AdminEntityExpressions.MemberPath(_title));
        return AdminEntityValues.Invariant(_titleMember.Read(row));
    }
}
