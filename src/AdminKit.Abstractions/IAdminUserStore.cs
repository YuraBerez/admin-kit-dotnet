namespace AdminKit;

/// <summary>
/// Reads the app users of one user type. Required for every user type. The host implements it and
/// registers it with <c>AdminKitBuilder.AddUserStore</c>; AdminKit resolves it as a keyed scoped
/// service in a new scope for every call. A store returns no passwords, password hashes, tokens or
/// other secrets.
/// </summary>
/// <remarks>
/// <para>
/// Type scope, for every member of this interface and of the capability interfaces
/// (<see cref="IAdminUserProfileStore"/>, <see cref="IAdminUserEmailStore"/>,
/// <see cref="IAdminUserPasswordStore"/>, <see cref="IAdminUserBlockStore"/>): the store sees and
/// changes only users of its own user type. An ID of a user of another type, or of no user, is
/// "not found": <see cref="FindAsync"/> returns null, a write returns
/// <see cref="AdminUserResult.NotFound"/> and changes nothing, and <see cref="SearchAsync"/> never
/// returns it. Otherwise an admin with the permissions of one type can read or change users of
/// another type. A store class that serves several keys reads its key with
/// <c>[ServiceKey]</c> and filters by it.
/// </para>
/// <para>
/// Cancellation: every member honors its <see cref="CancellationToken"/>. AdminKit cancels it when
/// the store timeout of the user type ends or the admin leaves the page.
/// </para>
/// </remarks>
public interface IAdminUserStore
{
    /// <summary>One page of the users of this type that match the query. The store applies the search, the filters and the sort.</summary>
    /// <param name="query">The query; AdminKit checked it against the field descriptors.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken);

    /// <summary>The user, or null when no user of this type has this ID.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The details, or null.</returns>
    Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken);
}

/// <summary>Capability <see cref="AdminUserCapabilities.EditProfile"/>: changes the editable profile fields. The type scope rule of <see cref="IAdminUserStore"/> applies.</summary>
public interface IAdminUserProfileStore : IAdminUserStore
{
    /// <summary>Changes the profile fields of a user.</summary>
    /// <param name="change">The changed fields.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result.</returns>
    Task<AdminUserResult> UpdateProfileAsync(AdminUserProfileChange change, CancellationToken cancellationToken);
}

/// <summary>
/// Capability <see cref="AdminUserCapabilities.ChangeEmail"/>: starts an email change. The store
/// sends a confirmation to the new address; the change applies only after the user confirms it.
/// The store should also tell the old address that a change was requested. The type scope rule
/// of <see cref="IAdminUserStore"/> applies.
/// </summary>
public interface IAdminUserEmailStore : IAdminUserStore
{
    /// <summary>Starts an email change.</summary>
    /// <param name="change">The new email and the reason.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result.</returns>
    Task<AdminUserResult> RequestEmailChangeAsync(AdminUserEmailChange change, CancellationToken cancellationToken);
}

/// <summary>
/// Capability <see cref="AdminUserCapabilities.ResetPassword"/>: the store creates the reset token
/// and sends the message. The token never returns to AdminKit. The type scope rule of
/// <see cref="IAdminUserStore"/> applies.
/// </summary>
public interface IAdminUserPasswordStore : IAdminUserStore
{
    /// <summary>Sends a password reset message to the user.</summary>
    /// <param name="request">The user and the reason.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result.</returns>
    Task<AdminUserResult> SendPasswordResetAsync(AdminUserPasswordReset request, CancellationToken cancellationToken);
}

/// <summary>
/// Capability <see cref="AdminUserCapabilities.Block"/>: blocks and unblocks sign-in. What a block
/// also does (for example revoke sessions and tokens) is the store's business. The type scope rule
/// of <see cref="IAdminUserStore"/> applies.
/// </summary>
public interface IAdminUserBlockStore : IAdminUserStore
{
    /// <summary>Blocks or unblocks a user.</summary>
    /// <param name="change">The user, the new state and the reason.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The result.</returns>
    Task<AdminUserResult> SetBlockedAsync(AdminUserBlockChange change, CancellationToken cancellationToken);
}
