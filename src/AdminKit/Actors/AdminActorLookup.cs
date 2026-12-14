using AdminKit.Users;

namespace AdminKit.Actors;

/// <summary>
/// What a list component calls: it builds the <see cref="AdminActorScope"/> of the signed-in admin (the
/// <c>users.&lt;key&gt;.read</c> permissions the admin holds) and calls the <see cref="IAdminActorResolver"/> once.
/// The host does not build the scope, so a host cannot widen it by mistake.
/// </summary>
internal sealed class AdminActorLookup(IAdminActorResolver resolver, IAdminAuthorization authorization, AdminUserTypeCatalog userTypes)
{
    public async Task<IReadOnlyDictionary<AdminActorRef, string>> ResolveAsync(IReadOnlyCollection<AdminActorRef> actors, CancellationToken cancellationToken)
    {
        var wanted = actors.Select(a => a.UserType).Where(t => t is not null).Distinct().ToList();
        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in wanted)
        {
            if (userTypes.Find(key) is { } type)
            {
                var permission = type.Permission(AdminUserVerbs.Read);
                if (await authorization.HasPermissionAsync(permission, cancellationToken).ConfigureAwait(false))
                {
                    permissions.Add(permission);
                }
            }
        }

        return await resolver.ResolveAsync(actors, new AdminActorScope { Permissions = permissions }, cancellationToken).ConfigureAwait(false);
    }
}
