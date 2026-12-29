using System.Collections.Concurrent;

namespace AdminKit.Sample;

/// <summary>A partner of the sample application.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Email">The email address.</param>
/// <param name="IsBlocked">True when the partner cannot sign in.</param>
public sealed record Partner(string Id, string Name, string Email, bool IsBlocked);

/// <summary>
/// The in-memory partners. AdminKit creates a store in a new scope for each call, so the data
/// lives in this singleton and not in the store.
/// </summary>
public sealed class PartnerDirectory
{
    /// <summary>The partners by ID.</summary>
    public ConcurrentDictionary<string, Partner> Partners { get; } = new(StringComparer.Ordinal)
    {
        ["p-1"] = new("p-1", "Northwind Studio", "studio@example.com", false),
        ["p-2"] = new("p-2", "Contoso Travel", "travel@example.com", false),
        ["p-3"] = new("p-3", "Fabrikam Outdoors", "outdoors@example.com", true),
        ["p-4"] = new("p-4", "Tailspin Gear", "gear@example.com", false),
        ["p-5"] = new("p-5", "Litware Supply", "supply@example.com", false),
    };
}

/// <summary>
/// The store of the user type <c>partner</c>, over <see cref="PartnerDirectory"/>. It shows a
/// second type with fewer capabilities: block only.
/// </summary>
public sealed class PartnerStore(PartnerDirectory directory) : IAdminUserBlockStore
{
    private readonly ConcurrentDictionary<string, Partner> _partners = directory.Partners;

    /// <inheritdoc />
    public Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var partners = _partners.Values.AsEnumerable();
        if (query.Search is { Length: > 0 } search)
        {
            partners = partners.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Email.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        if (query.Blocked is { } blocked)
        {
            partners = partners.Where(p => p.IsBlocked == blocked);
        }

        var all = (query.SortDescending ? partners.OrderByDescending(p => p.Name, StringComparer.Ordinal) : partners.OrderBy(p => p.Name, StringComparer.Ordinal)).ToList();
        return Task.FromResult(new AdminUserList
        {
            Items = [.. all.Skip(query.PageIndex * query.PageSize).Take(query.PageSize).Select(Summary)],
            TotalCount = all.Count,
        });
    }

    /// <inheritdoc />
    public Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(_partners.TryGetValue(userId, out var partner)
            ? new AdminUserDetails { Id = partner.Id, DisplayName = partner.Name, Email = partner.Email, IsBlocked = partner.IsBlocked }
            : null);

    /// <inheritdoc />
    public Task<AdminUserResult> SetBlockedAsync(AdminUserBlockChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!_partners.TryGetValue(change.UserId, out var partner))
        {
            return Task.FromResult(AdminUserResult.NotFound());
        }

        if (partner.IsBlocked == change.Blocked)
        {
            return Task.FromResult(AdminUserResult.Conflict());
        }

        _partners[partner.Id] = partner with { IsBlocked = change.Blocked };
        return Task.FromResult(AdminUserResult.Success());
    }

    private static AdminUserSummary Summary(Partner partner) =>
        new() { Id = partner.Id, DisplayName = partner.Name, Email = partner.Email, IsBlocked = partner.IsBlocked };
}
