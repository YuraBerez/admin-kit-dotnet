using AdminKit.Data;
using AdminKit.Users;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Actors;

/// <summary>
/// The default <see cref="IAdminActorResolver"/>. Admin account names show to every admin who can open
/// the page; they come from one query for the page, with a 60 second cache. A user name shows only when
/// the caller holds <c>users.&lt;key&gt;.read</c> of the user type; it comes from the user store of the type
/// (it has no batch call, so one find for each ID, four at a time) and is never cached.
/// </summary>
internal sealed class AdminActorResolver(
    AdminDbContextFactory contexts,
    AdminActorNameCache cache,
    AdminUserTypeCatalog userTypes,
    IAdminUserService users) : IAdminActorResolver
{
    public const int MaxActors = 100;

    public async Task<IReadOnlyDictionary<AdminActorRef, string>> ResolveAsync(IReadOnlyCollection<AdminActorRef> actors, AdminActorScope caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(caller);
        var result = new Dictionary<AdminActorRef, string>();
        var distinct = actors.Where(a => a is { Id.Length: > 0 }).Distinct().Take(MaxActors).ToList();

        await ResolveAdminsAsync(distinct.Where(a => a.UserType is null), result, cancellationToken).ConfigureAwait(false);

        var allowed = distinct
            .Where(a => a.UserType is not null && caller.Permissions.Contains($"{AdminUserTypeCatalog.ModuleId}.{a.UserType}.{AdminUserVerbs.Read}"))
            .ToList();
        var found = new System.Collections.Concurrent.ConcurrentDictionary<AdminActorRef, string>();
        await Parallel.ForEachAsync(allowed, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (actor, ct) =>
        {
            if (userTypes.Find(actor.UserType) is not { } type)
            {
                return;
            }

            try
            {
                if (await users.FindAsync(type, actor.Id, ct).ConfigureAwait(false) is { } details)
                {
                    found[actor] = details.DisplayName;
                }
            }
            catch (Exception ex) when (ex is AdminUserStoreException or AdminForbiddenException)
            {
                // A store that fails shows the short ID: the page does not break for a name.
            }
        }).ConfigureAwait(false);

        foreach (var (actor, name) in found)
        {
            result[actor] = name;
        }

        return result;
    }

    private async Task ResolveAdminsAsync(IEnumerable<AdminActorRef> actors, Dictionary<AdminActorRef, string> result, CancellationToken cancellationToken)
    {
        var misses = new Dictionary<Guid, AdminActorRef>();
        foreach (var actor in actors)
        {
            if (!Guid.TryParse(actor.Id, out var id))
            {
                continue;
            }

            if (await cache.TryGetAsync(id, cancellationToken).ConfigureAwait(false) is { } name)
            {
                result[actor] = name;
            }
            else
            {
                misses[id] = actor;
            }
        }

        if (misses.Count == 0)
        {
            return;
        }

        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var ids = misses.Keys.ToList();
            var rows = await context.Admins.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.DisplayName }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.DisplayName))
                {
                    continue;
                }

                await cache.SetAsync(row.Id, row.DisplayName, cancellationToken).ConfigureAwait(false);
                result[misses[row.Id]] = row.DisplayName;
            }
        }
    }
}
