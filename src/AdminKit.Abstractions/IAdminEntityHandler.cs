namespace AdminKit;

/// <summary>
/// The write hook of a host entity, for a host that keeps its writes behind its own commands, unit
/// of work and domain rules. Register it with <c>AdminEntityOptions&lt;TEntity&gt;.UseHandler</c>.
/// When an entity has a handler, AdminKit never writes the entity through the <c>DbContext</c>:
/// create, update and delete call the handler. The list, the detail page and the export still read
/// through the <c>DbContext</c>.
/// <para>
/// Before a call, AdminKit parses and checks the form values (the EF model, DataAnnotations and the
/// field rules), checks the permission, and writes the attempted audit entry. Before an update or a
/// delete, it finds the row by key through the base scope (host query filters, <c>e.Query</c>, not
/// soft-deleted): when the row is not found, the handler is not called. After the call it writes
/// the audit result. The handler does the rest: its own checks, the change and the save. The row
/// check of <c>e.Validate</c> and <see cref="System.ComponentModel.DataAnnotations.IValidatableObject"/>
/// are for the EF path only.
/// </para>
/// <para>
/// The handler is a keyed scoped service. It runs in a new DI scope for each call, with the timeout
/// of the entity, and can get <see cref="IAdminContext"/> (the actor, the IP address, the correlation
/// ID) by injection. An exception goes to the audit as a failure with its type name, and the form
/// shows a general error. AdminKit calls only the methods of the operations that the entity enables;
/// return <see cref="AdminEntityResult.Rejected(string)"/> from the others.
/// </para>
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
public interface IAdminEntityHandler<TEntity>
    where TEntity : class
{
    /// <summary>Creates a row. <see cref="AdminEntityChange{TEntity}.Id"/> is null.</summary>
    /// <param name="change">The values of the form.</param>
    /// <param name="cancellationToken">Cancels the call (also at the timeout of the entity).</param>
    /// <returns>The result; a success gives the key of the new row.</returns>
    Task<AdminEntityResult> CreateAsync(AdminEntityChange<TEntity> change, CancellationToken cancellationToken);

    /// <summary>Changes a row that the scope guard found.</summary>
    /// <param name="change">The key and the changed values.</param>
    /// <param name="cancellationToken">Cancels the call (also at the timeout of the entity).</param>
    /// <returns>The result.</returns>
    Task<AdminEntityResult> UpdateAsync(AdminEntityChange<TEntity> change, CancellationToken cancellationToken);

    /// <summary>Deletes a row that the scope guard found. <see cref="AdminEntityChange{TEntity}.Values"/> is empty and the reason is set.</summary>
    /// <param name="change">The key and the reason.</param>
    /// <param name="cancellationToken">Cancels the call (also at the timeout of the entity).</param>
    /// <returns>The result.</returns>
    Task<AdminEntityResult> DeleteAsync(AdminEntityChange<TEntity> change, CancellationToken cancellationToken);
}
