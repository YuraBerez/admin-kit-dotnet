namespace AdminKit;

/// <summary>
/// Turns actor IDs into names for the lists (<c>AdminActorName</c>). A host can replace the default
/// implementation. One call resolves all the IDs of a page, not one call for each row.
/// </summary>
public interface IAdminActorResolver
{
    /// <summary>Resolves the names of the actors.</summary>
    /// <param name="actors">The actors, at most 100.</param>
    /// <param name="caller">What the signed-in admin may see. A name that the caller may not see must not be returned.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The names of the known and allowed actors. An unknown or hidden actor is not in the result, and the result never says which of the two it is.</returns>
    Task<IReadOnlyDictionary<AdminActorRef, string>> ResolveAsync(IReadOnlyCollection<AdminActorRef> actors, AdminActorScope caller, CancellationToken cancellationToken = default);
}

/// <summary>An actor to resolve: an admin account, or an app user of one user type.</summary>
/// <param name="Id">The ID: the admin ID (a GUID) or the ID of the user in the store of the user type.</param>
/// <param name="UserType">The key of the user type for an app user, or null for an admin account.</param>
public sealed record AdminActorRef(string Id, string? UserType = null);

/// <summary>What the caller of a resolve may see.</summary>
public sealed record AdminActorScope
{
    /// <summary>The permissions of the signed-in admin that matter for names, for example <c>users.customer.read</c>.</summary>
    public IReadOnlySet<string> Permissions { get; init; } = new HashSet<string>();
}
