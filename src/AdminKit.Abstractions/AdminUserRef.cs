namespace AdminKit;

/// <summary>
/// An app user (not an admin): the user type key of its store and the user ID in that store. A
/// user tab gets it as its <c>User</c> parameter.
/// </summary>
/// <param name="UserType">The user type key, for example <c>customer</c>.</param>
/// <param name="UserId">The ID of the user in the store of that type.</param>
public sealed record AdminUserRef(string UserType, string UserId);
