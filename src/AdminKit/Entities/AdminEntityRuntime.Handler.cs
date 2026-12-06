using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Entities;

/// <summary>
/// The handler write path (docs/plans/entity-crud.md, section 7): with <c>UseHandler</c>, create,
/// update and delete call the keyed <see cref="IAdminEntityHandler{TEntity}"/> of the entity and
/// never write through the context. The service already checked the field values (steps 1 to 4) and
/// the permission. Here, in the child scope of the call: the scope guard (an untracked read of the
/// row through the read pipeline base; a missing row gives not found and no handler call), the
/// audit around the call, and two untracked reads of the row (before the call and after a success)
/// for the audit values. The reads are outside the host transaction, so a parallel write can show
/// in the diff.
/// </summary>
internal sealed partial class AdminEntity<TContext, TEntity>
{
    private async Task<AdminEntityWriteResult> HandleAsync(IServiceProvider services, AdminEntityWrite write, string verb, CancellationToken cancellationToken)
    {
        var (context, owned) = Required(services);
        using (owned)
        {
            var handler = services.GetRequiredKeyedService<IAdminEntityHandler<TEntity>>(Key);
            var create = verb == AdminEntityVerbs.Create;
            var delete = verb == AdminEntityVerbs.Delete;
            var row = create ? null : await GuardAsync(context, write.Id, tracked: false, cancellationToken).ConfigureAwait(false);
            object? before = row is null ? null : delete ? AdminEntityAudit.Deleted(Title(row)) : AdminEntityAudit.Shape(this, write.Values.Keys, m => m.Read(row));
            var entry = AdminEntityAudit.Entry(this, verb, write.Id, before, write.Reason);
            return await Audit(services).WriteAroundAsync(
                entry,
                async ct =>
                {
                    if (!create && row is null)
                    {
                        return AdminEntityWriteResult.NotFound();
                    }

                    var change = new AdminEntityChange<TEntity>(write.Id, write.Values, write.Version, write.Reason, e => ApplySettable(e, write.Values));
                    var task = create ? handler.CreateAsync(change, ct) : delete ? handler.DeleteAsync(change, ct) : handler.UpdateAsync(change, ct);
                    var result = await task.ConfigureAwait(false)
                        ?? throw new InvalidOperationException($"The handler of the entity '{Key}' returned null from {verb}.");
                    return await MapAsync(services, context, write, result, create, delete, ct).ConfigureAwait(false);
                },
                r => AdminEntityAudit.Result(this, r),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Maps the result of a handler to a write result; a success reads the row again for the audit values (not for a delete).</summary>
    private async Task<AdminEntityWriteResult> MapAsync(IServiceProvider services, TContext context, AdminEntityWrite write, AdminEntityResult result, bool create, bool delete, CancellationToken cancellationToken)
    {
        var values = services.GetRequiredService<AdminEntityValues>();
        switch (result.Error)
        {
            case AdminEntityError.None:
                var id = result.Id ?? write.Id;
                if (delete)
                {
                    return AdminEntityWriteResult.Success(id);
                }

                // A create without the key of the new row: the audit gets the field keys only, the form opens the list.
                return AdminEntityWriteResult.Success(id, id is null ? AdminEntityAudit.Shape(this, write.Values.Keys, _ => null, values: false) : await AfterAsync(context, write, id).ConfigureAwait(false));
            case AdminEntityError.NotFound:
                return AdminEntityWriteResult.NotFound();
            case AdminEntityError.Conflict:
                return AdminEntityWriteResult.Conflict(result.Message is null ? null : values.Message(this, result.Message));
            case AdminEntityError.Invalid:
                var errors = new Dictionary<string, string>(StringComparer.Ordinal);
                var messages = result.FieldErrors.Select(e => (Key: Field(e.Key) is null ? string.Empty : e.Key, Text: values.Message(this, e.Value)));
                if (result.Message is not null)
                {
                    messages = messages.Prepend((string.Empty, values.Message(this, result.Message)));
                }

                foreach (var (key, text) in messages)
                {
                    errors[key] = errors.TryGetValue(key, out var earlier) ? earlier + " " + text : text;
                }

                if (errors.Count == 0)
                {
                    errors[string.Empty] = values.Message(this, "EntityRowInvalid");
                }

                return AdminEntityWriteResult.Invalid(errors);
            default:
                return AdminEntityWriteResult.Rejected(values.Message(this, result.Message ?? "EntityWriteRejected"));
        }
    }

    /// <summary>The time limit of the read after a successful handler call.</summary>
    internal static readonly TimeSpan AfterReadTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The <c>after</c> shape of a successful handler call: the values of a second read. The handler
    /// already wrote, so a failure of this read must not make the write look failed (the admin
    /// could repeat a create): it gives the keys only and <c>"after_values": "unavailable"</c>. The
    /// read has its own short time limit, not the token of the call.
    /// </summary>
    private async Task<Dictionary<string, object?>> AfterAsync(TContext context, AdminEntityWrite write, string id)
    {
        try
        {
            using var limit = new CancellationTokenSource(AfterReadTimeout);
            if (await GuardAsync(context, id, tracked: false, limit.Token).ConfigureAwait(false) is { } after)
            {
                return AdminEntityAudit.Shape(this, write.Values.Keys, m => m.Read(after));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var shape = AdminEntityAudit.Shape(this, write.Values.Keys, _ => null, values: false);
            shape["after_values"] = "unavailable";
            return shape;
        }

        return AdminEntityAudit.Shape(this, write.Values.Keys, _ => null, values: false);
    }

    /// <summary><see cref="AdminEntityChange{TEntity}.ApplyTo"/>: the values of the fields that have a setter.</summary>
    private void ApplySettable(TEntity row, IReadOnlyDictionary<string, object?> values)
    {
        foreach (var (key, value) in values)
        {
            if (Field(key) is { CanSet: true } field)
            {
                field.Write(row, value);
            }
        }
    }
}
