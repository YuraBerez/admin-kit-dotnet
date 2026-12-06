namespace AdminKit;

/// <summary>
/// One write of the admin form for an <see cref="IAdminEntityHandler{TEntity}"/>. AdminKit creates
/// it. The values are only registered fields that the form can write, that changed (all set fields
/// on create), and that passed the field checks.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
public sealed class AdminEntityChange<TEntity>
    where TEntity : class
{
    private readonly Action<TEntity> _apply;

    internal AdminEntityChange(string? id, IReadOnlyDictionary<string, object?> values, IReadOnlyList<object?>? originalVersion, string? reason, Action<TEntity> apply)
    {
        Id = id;
        Values = values;
        OriginalVersion = originalVersion;
        Reason = reason;
        _apply = apply;
    }

    /// <summary>The key of the row as invariant text (a <see cref="Guid"/> in the format <c>D</c>), or null on create.</summary>
    public string? Id { get; }

    /// <summary>
    /// The values by field key (for example <c>name</c>, or the key of a computed field), typed for
    /// the field: the member type without nullable, <see cref="AdminLatLng"/> for a pair, or null to
    /// clear a value.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Values { get; }

    /// <summary>
    /// The values of the concurrency tokens of the EF model (in model order) that the form loaded, or
    /// null (a create, a delete, or no token). Compare them with the row to find a change by another
    /// writer, and return <see cref="AdminEntityResult.Conflict(string?)"/>.
    /// </summary>
    public IReadOnlyList<object?>? OriginalVersion { get; }

    /// <summary>The reason of the admin, or null. Always set for a delete.</summary>
    public string? Reason { get; }

    /// <summary>
    /// Sets the values on an entity with the registered setters: a member with a public setter, or
    /// the <c>set</c> of a computed field. A member without a public setter is not set: read its
    /// value from <see cref="Values"/>.
    /// </summary>
    /// <param name="entity">The entity to change, for example a row that the handler loaded.</param>
    public void ApplyTo(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _apply(entity);
    }
}
