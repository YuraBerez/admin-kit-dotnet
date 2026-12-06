namespace AdminKit;

/// <summary>
/// A row of a host entity: the entity key of its registration and the key of the row as invariant
/// text. It is the target of an action on entity rows
/// (<see cref="AdminActionDefinition{TTarget}.EntityKey"/>).
/// </summary>
/// <param name="EntityKey">The entity key, for example <c>product</c>.</param>
/// <param name="Id">The key of the row as invariant text (a Guid in the <c>D</c> format, or a number).</param>
public sealed record AdminEntityRef(string EntityKey, string Id);
