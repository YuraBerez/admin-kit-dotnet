using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Entities;

/// <summary>
/// The built-in actions of an entity (docs/plans/entity-crud.md, section 9):
/// <c>entities.&lt;key&gt;.delete</c> on a selection (with the Delete operation) and
/// <c>entities.&lt;key&gt;.restore</c> on a deleted row (<see cref="AdminEntity.CanRestore"/>), both
/// with the permission <c>entities.&lt;key&gt;.delete</c>, a confirmation and a reason. They call
/// <see cref="IAdminEntityService"/>, which checks the permissions again, applies the scope guard
/// and writes the audit entries (a delete of an entity with a handler calls the handler; an entity
/// with a handler has no restore, see <see cref="AdminEntity.CanRestore"/>); so the runner neither guards nor audits them
/// (<see cref="AdminActionDefinition{TTarget}.ChecksItself"/>).
/// </summary>
internal static class AdminEntityActions
{
    /// <summary>The built-in actions of the entity, then its host actions (<c>e.AddAction</c>) with the entity key set.</summary>
    public static IEnumerable<AdminActionDefinition<AdminEntityRef>> For(AdminEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (entity.Has(AdminEntityOperations.Delete))
        {
            yield return Define(entity, AdminEntityVerbs.Delete, "EntityActionDelete", AdminActionScope.Bulk, onDeletedRows: false, (rows, id, reason, ct) => rows.DeleteAsync(entity, id, reason, ct), "EntityDeletedDone");
        }

        if (entity.CanRestore)
        {
            yield return Define(entity, AdminEntityVerbs.Restore, "EntityActionRestore", AdminActionScope.Row, onDeletedRows: true, (rows, id, reason, ct) => rows.RestoreAsync(entity, id, reason, ct), "EntityRestoredDone");
        }

        foreach (var action in entity.HostActions)
        {
            yield return action.EntityKey is null
                ? new AdminActionDefinition<AdminEntityRef>
                {
                    Id = action.Id,
                    Title = action.Title,
                    Permission = action.Permission,
                    RunAsync = action.RunAsync,
                    Scope = action.Scope,
                    RequiresConfirmation = action.RequiresConfirmation,
                    RequiresReason = action.RequiresReason,
                    UserType = action.UserType,
                    EntityKey = entity.Key,
                    Order = action.Order,
                }
                : action;
        }
    }

    /// <summary>The message of a write result: a key of the AdminKit strings.</summary>
    public static AdminActionResult Result(AdminEntityWriteResult result, string successKey)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Status switch
        {
            AdminEntityWriteStatus.Succeeded => AdminActionResult.Success(message: successKey),
            AdminEntityWriteStatus.NotFound => AdminActionResult.Failure("EntityWriteNotFound"),
            AdminEntityWriteStatus.InUse => AdminActionResult.Failure("EntityWriteInUse"),
            AdminEntityWriteStatus.Conflict => AdminActionResult.Failure(result.Message ?? "EntityWriteConflict"),
            AdminEntityWriteStatus.Rejected => AdminActionResult.Failure(result.Message ?? "EntityWriteRejected"),
            AdminEntityWriteStatus.Duplicate => AdminActionResult.Failure("EntityWriteDuplicate"),
            _ => AdminActionResult.Failure("EntityWriteInvalid"),
        };
    }

    private static AdminActionDefinition<AdminEntityRef> Define(
        AdminEntity entity,
        string verb,
        string title,
        AdminActionScope scope,
        bool onDeletedRows,
        Func<IAdminEntityService, string, string, CancellationToken, Task<AdminEntityWriteResult>> write,
        string successKey) => new()
        {
            Id = entity.Permission(verb),
            Title = title,
            Permission = entity.Permission(AdminEntityVerbs.Delete),
            Scope = scope,
            RequiresConfirmation = true,
            RequiresReason = true,
            EntityKey = entity.Key,
            Order = -100,
            ChecksItself = true,
            OnDeletedRows = onDeletedRows,
            RunAsync = async (context, cancellationToken) =>
            {
                try
                {
                    var result = await write(context.Services.GetRequiredService<IAdminEntityService>(), context.Target.Id, context.Reason!, cancellationToken).ConfigureAwait(false);
                    return Result(result, successKey);
                }
                catch (AdminEntityException ex)
                {
                    // The service already logged it and the audit has the failed entry.
                    return AdminActionResult.Failure(ex.TimedOut ? "EntityWriteTimeout" : "EntityWriteFailed");
                }
            },
        };
}
