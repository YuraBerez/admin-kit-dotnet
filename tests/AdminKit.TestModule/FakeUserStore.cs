using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.TestModule;

/// <summary>
/// A store with every capability over <see cref="FakeUserData"/>. One class serves several keys: it
/// reads its key with <c>[ServiceKey]</c> and sees only the users of that key (the type scope rule).
/// </summary>
public class FakeUserStore : IAdminUserProfileStore, IAdminUserEmailStore, IAdminUserPasswordStore, IAdminUserBlockStore, IAdminUserStatsStore, IDisposable
{
    private readonly string _key;
    private readonly FakeUserData _data;
    private readonly IAdminContext _context;
    private readonly int _instance;

    /// <summary>Creates the store for a key.</summary>
    public FakeUserStore([ServiceKey] string key, FakeUserData data, IAdminContext context)
    {
        ArgumentNullException.ThrowIfNull(data);
        _key = key;
        _data = data;
        _context = context;
        _instance = data.OnCreated();
    }

    /// <inheritdoc />
    public async Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await _data.BeforeCallAsync(_key, "search", _context, _instance, cancellationToken).ConfigureAwait(false);
        _data.LastQuery = query;
        var users = Own().Where(u => Matches(u, query));
        users = (query.SortBy, query.SortDescending) switch
        {
            ("email", false) => users.OrderBy(u => u.Email, StringComparer.Ordinal),
            ("email", true) => users.OrderByDescending(u => u.Email, StringComparer.Ordinal),
            ("created_at", false) => users.OrderBy(u => u.CreatedAt),
            ("created_at", true) => users.OrderByDescending(u => u.CreatedAt),
            (_, true) => users.OrderByDescending(u => u.DisplayName, StringComparer.Ordinal),
            _ => users.OrderBy(u => u.DisplayName, StringComparer.Ordinal),
        };
        var all = users.ToList();
        var page = all.Skip(query.PageIndex * query.PageSize).Take(query.PageSize).Select(Summary).Concat(_data.ExtraItems).ToList();
        return new AdminUserList
        {
            Items = page,
            TotalCount = _data.NoTotal ? null : all.Count,
            HasMore = (query.PageIndex + 1) * query.PageSize < all.Count,
        };
    }

    /// <inheritdoc />
    public async Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken)
    {
        await _data.BeforeCallAsync(_key, "find", _context, _instance, cancellationToken).ConfigureAwait(false);
        return Own().FirstOrDefault(u => u.Id == userId) is { } user
            ? new AdminUserDetails
            {
                Id = user.Id,
                DisplayName = user.DisplayName,
                Email = user.Email,
                PendingEmail = user.PendingEmail,
                IsBlocked = user.IsBlocked,
                CreatedAt = user.CreatedAt,
                LastSignInAt = user.LastSignInAt,
                Values = user.Values,
                Version = user.Version,
            }
            : null;
    }

    /// <inheritdoc />
    public Task<AdminUserResult> UpdateProfileAsync(AdminUserProfileChange change, CancellationToken cancellationToken) => WriteAsync(change?.UserId, "edit", change, cancellationToken);

    /// <inheritdoc />
    public Task<AdminUserResult> RequestEmailChangeAsync(AdminUserEmailChange change, CancellationToken cancellationToken) => WriteAsync(change?.UserId, "change_email", change, cancellationToken);

    /// <inheritdoc />
    public Task<AdminUserResult> SendPasswordResetAsync(AdminUserPasswordReset request, CancellationToken cancellationToken) => WriteAsync(request?.UserId, "reset_password", request, cancellationToken);

    /// <inheritdoc />
    public Task<AdminUserResult> SetBlockedAsync(AdminUserBlockChange change, CancellationToken cancellationToken) => WriteAsync(change?.UserId, "block", change, cancellationToken);

    /// <inheritdoc />
    public AdminUserStatsParts Supported => _data.Throw is { } failure ? throw failure : _data.StatsParts;

    /// <inheritdoc />
    public async Task<long> CountCreatedAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await StatsAsync("stats_created", AdminUserStatsParts.Created, cancellationToken).ConfigureAwait(false);
        return Own().Count(u => u.CreatedAt is { } at && at >= since && at < before);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AdminDayCount>> CountCreatedPerDayAsync(DateOnly firstDay, int days, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        await StatsAsync("stats_per_day", AdminUserStatsParts.Created, cancellationToken).ConfigureAwait(false);
        var local = Own().Where(u => u.CreatedAt is not null).Select(u => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(u.CreatedAt!.Value, zone).DateTime)).ToList();
        return [.. Enumerable.Range(0, days).Select(i => firstDay.AddDays(i)).Select(day => new AdminDayCount(day, local.Count(d => d == day)))];
    }

    /// <inheritdoc />
    public async Task<long> CountActiveAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await StatsAsync("stats_active", AdminUserStatsParts.LastSignIn, cancellationToken).ConfigureAwait(false);
        return Own().Count(u => u.LastSignInAt is { } at && at >= since && at < before);
    }

    /// <inheritdoc />
    public async Task<long> CountBlockedAsync(CancellationToken cancellationToken)
    {
        await StatsAsync("stats_blocked", AdminUserStatsParts.Blocked, cancellationToken).ConfigureAwait(false);
        return Own().Count(u => u.IsBlocked);
    }

    /// <inheritdoc />
    public async Task<long> CountUnconfirmedEmailAsync(CancellationToken cancellationToken)
    {
        await StatsAsync("stats_unconfirmed", AdminUserStatsParts.EmailConfirmation, cancellationToken).ConfigureAwait(false);
        return Own().Count(u => u.Email is not null && u.PendingEmail is not null);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AdminUserSummary>> LatestCreatedAsync(int count, CancellationToken cancellationToken)
    {
        await StatsAsync("stats_latest", AdminUserStatsParts.Created, cancellationToken).ConfigureAwait(false);
        return [.. Own().Where(u => u.CreatedAt is not null).OrderByDescending(u => u.CreatedAt).Take(count).Select(Summary)];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _data.OnDisposed();
        GC.SuppressFinalize(this);
    }

    private async Task StatsAsync(string operation, AdminUserStatsParts part, CancellationToken cancellationToken)
    {
        if (!_data.StatsParts.HasFlag(part))
        {
            throw new NotSupportedException($"The fake store does not support {part}.");
        }

        await _data.BeforeCallAsync(_key, operation, _context, _instance, cancellationToken).ConfigureAwait(false);
    }

    private IEnumerable<FakeUser> Own() => _data.Users.Where(u => u.Type == _key);

    private async Task<AdminUserResult> WriteAsync(string? userId, string operation, object? request, CancellationToken cancellationToken)
    {
        await _data.BeforeCallAsync(_key, operation, _context, _instance, cancellationToken).ConfigureAwait(false);
        if (!Own().Any(u => u.Id == userId))
        {
            return AdminUserResult.NotFound();
        }

        _data.Writes++;
        _data.Requests.Enqueue(request!);
        return _data.ResultFor.TryGetValue(userId!, out var result) ? result : _data.WriteResult ?? AdminUserResult.Success();
    }

    private static bool Matches(FakeUser user, AdminUserQuery query)
    {
        if (query.Search is { } search && !(user.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase) || (user.Email?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            return false;
        }

        if (query.Blocked is { } blocked && user.IsBlocked != blocked)
        {
            return false;
        }

        return query.Filters.All(f => user.Values.TryGetValue(f.Key, out var value) && (value is string s && f.Value is string t ? s.Contains(t, StringComparison.OrdinalIgnoreCase) : Equals(value, f.Value)));
    }

    private static AdminUserSummary Summary(FakeUser user) =>
        new() { Id = user.Id, DisplayName = user.DisplayName, Email = user.Email, IsBlocked = user.IsBlocked, CreatedAt = user.CreatedAt, Values = user.Values };
}

/// <summary>A read-only store (no capability interface) over <see cref="FakeUserData"/>.</summary>
public sealed class ReadOnlyUserStore([ServiceKey] string key, FakeUserData data, IAdminContext context) : IAdminUserStore, IDisposable
{
    private readonly FakeUserStore _inner = new(key, data, context);

    /// <inheritdoc />
    public Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken) => _inner.SearchAsync(query, cancellationToken);

    /// <inheritdoc />
    public Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken) => _inner.FindAsync(userId, cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _inner.Dispose();
}

/// <summary>The user types of the tests: <c>customer</c> (<see cref="FakeUserStore"/>, every capability, these fields) and <c>partner</c> (<see cref="ReadOnlyUserStore"/>).</summary>
public static class FakeUserTypes
{
    /// <summary>The fields of the customer type.</summary>
    public static IReadOnlyList<AdminUserField> CustomerFields { get; } =
    [
        new() { Key = "plan", Label = "Plan", Kind = AdminUserFieldKind.Choice, ShowInList = true, Filterable = true, Sortable = true, Editable = true, Required = true, AuditValues = true, Choices = [new("free", "Free"), new("pro", "Pro")] },
        new() { Key = "verified", Label = "Verified", Kind = AdminUserFieldKind.Boolean, ShowInList = true, Filterable = true },
        new() { Key = "website", Label = "Website", Kind = AdminUserFieldKind.Url, ShowInList = true, Editable = true },
        new() { Key = "note", Label = "Note", Kind = AdminUserFieldKind.Text, Filterable = true, Editable = true, MaxLength = 20, Pattern = "^[a-z ]*$" },
        new() { Key = "score", Label = "Score", Kind = AdminUserFieldKind.WholeNumber, Editable = true, Min = 0L, Max = 100L },
        new() { Key = "renews_at", Label = "Renews", Kind = AdminUserFieldKind.DateTime, Editable = true },
    ];
}
