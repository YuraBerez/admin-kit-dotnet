using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit;

/// <summary>
/// The user store of one Identity user type, over <see cref="UserManager{TUser}"/>. Every member
/// starts from <c>userManager.Users.Where(filter)</c>; no member finds a user another way
/// (docs/plans/identity.md, section 5). It holds no state: AdminKit resolves it in a new scope for
/// every call.
/// </summary>
internal sealed class AdminIdentityUserStore<TUser, TKey> : IAdminUserStore
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    /// <summary>The capability interfaces that this store implements; the registration masks the capabilities with it.</summary>
    public const AdminUserCapabilities Implemented = AdminUserCapabilities.None;

    /// <summary>A lockout that ends on or after this time is a block, not a lockout after failed sign-ins (section 9).</summary>
    public static readonly DateTimeOffset BlockedFrom = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly Expression<Func<TUser, bool>> BlockedPredicate =
        u => u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd >= BlockedFrom;

    private static readonly Expression<Func<TUser, bool>> NotBlockedPredicate =
        u => !(u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd >= BlockedFrom);

    private readonly UserManager<TUser> _userManager;
    private readonly AdminIdentityTypeSettings<TUser> _settings;

    public AdminIdentityUserStore([ServiceKey] string key, UserManager<TUser> userManager, IServiceProvider services)
    {
        _userManager = userManager;
        _settings = services.GetRequiredKeyedService<AdminIdentityTypeSettings<TUser>>(key);
    }

    public static bool IsBlocked(TUser user) => user.LockoutEnabled && user.LockoutEnd is { } end && end >= BlockedFrom;

    public async Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        var users = BaseQuery();
        if (query.Search?.Trim() is { Length: > 0 } text)
        {
            if (_settings.Search is { } search)
            {
                // A custom search cannot widen the type. A null result is a store failure, which AdminKit logs and audits.
                var found = search(users, text) ?? throw new InvalidOperationException(
                    $"The custom Search of the user type '{_settings.Key}' returned null. Return a query, for example users.Where(...).");
                users = found.Where(_settings.Filter);
            }
            else
            {
                users = users.Where(DefaultSearch(text));
            }
        }

        if (query.Blocked is { } blocked)
        {
            users = users.Where(blocked ? BlockedPredicate : NotBlockedPredicate);
        }

        foreach (var (fieldKey, value) in query.Filters)
        {
            if (_settings.Field(fieldKey) is { Field.Filterable: true } field)
            {
                users = users.Where(FieldEquals(field, value));
            }
        }

        var sorted = Sort(users, query.SortBy, query.SortDescending);
        var pageSize = Math.Clamp(query.PageSize, 1, AdminUserQuery.MaxPageSize);
        var skip = Math.Max(query.PageIndex, 0) * pageSize;
        var page = sorted.Skip(skip).Take(_settings.CountTotal ? pageSize : pageSize + 1);
        var rows = await ToListAsync(page, cancellationToken).ConfigureAwait(false);

        long? total = null;
        bool hasMore;
        if (_settings.CountTotal)
        {
            total = await CountAsync(users, cancellationToken).ConfigureAwait(false);
            hasMore = skip + pageSize < total;
        }
        else
        {
            hasMore = rows.Count > pageSize;
            if (hasMore)
            {
                rows.RemoveAt(rows.Count - 1);
            }
        }

        var listFields = _settings.Fields.Where(f => f.Field.ShowInList).ToList();
        var items = rows.Select(u => new AdminUserSummary
        {
            Id = AdminIdentityKey<TKey>.Format(u.Id),
            DisplayName = DisplayName(u),
            Email = u.Email,
            IsBlocked = IsBlocked(u),
            CreatedAt = _settings.CreatedAt?.Invoke(u),
            Values = listFields.ToDictionary(f => f.Field.Key, f => f.Get(u), StringComparer.Ordinal),
        }).ToList();

        return new AdminUserList { Items = items, TotalCount = total, HasMore = hasMore };
    }

    public async Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await FindUserAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        return new AdminUserDetails
        {
            Id = AdminIdentityKey<TKey>.Format(user.Id),
            DisplayName = DisplayName(user),
            Email = user.Email,
            EmailConfirmed = user.EmailConfirmed,
            PendingEmail = null, // Identity keeps a pending change only in the token (Q8).
            IsBlocked = IsBlocked(user),
            CreatedAt = _settings.CreatedAt?.Invoke(user),
            LastSignInAt = _settings.LastSignInAt?.Invoke(user),
            Values = _settings.Fields.ToDictionary(f => f.Field.Key, f => f.Get(user), StringComparer.Ordinal),
            Version = user.ConcurrencyStamp,
        };
    }

    /// <summary>The user of this type with this ID, or null. The first step of every read by ID and of every write.</summary>
    private async Task<TUser?> FindUserAsync(string? userId, CancellationToken cancellationToken)
    {
        if (!AdminIdentityKey<TKey>.TryParse(userId, out var key))
        {
            return null;
        }

        var user = Expression.Parameter(typeof(TUser), "u");
        var byId = BaseQuery().Where(Expression.Lambda<Func<TUser, bool>>(AdminIdentityKey<TKey>.Equal(user, key), user));
        return byId.Provider is IAsyncQueryProvider
            ? await byId.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : byId.SingleOrDefault();
    }

    private IQueryable<TUser> BaseQuery() => _userManager.Users.Where(_settings.Filter);

    private string DisplayName(TUser user)
    {
        var name = _settings.DisplayName?.Invoke(user);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = !string.IsNullOrWhiteSpace(user.UserName) ? user.UserName
                : !string.IsNullOrWhiteSpace(user.Email) ? user.Email
                : AdminIdentityKey<TKey>.Format(user.Id);
        }

        return name;
    }

    /// <summary>A prefix of the normalized user name or email, or the exact ID when the text is a canonical ID.</summary>
    private Expression<Func<TUser, bool>> DefaultSearch(string text)
    {
        var user = Expression.Parameter(typeof(TUser), "u");
        Expression body = Expression.OrElse(
            AdminIdentityExpressions.StartsWith(Expression.Property(user, nameof(IdentityUser.NormalizedUserName)), _userManager.NormalizeName(text) ?? text),
            AdminIdentityExpressions.StartsWith(Expression.Property(user, nameof(IdentityUser.NormalizedEmail)), _userManager.NormalizeEmail(text) ?? text));
        if (AdminIdentityKey<TKey>.TryParse(text, out var key))
        {
            body = Expression.OrElse(body, AdminIdentityKey<TKey>.Equal(user, key));
        }

        return Expression.Lambda<Func<TUser, bool>>(body, user);
    }

    private static Expression<Func<TUser, bool>> FieldEquals(AdminIdentityFieldMap<TUser> field, object value)
    {
        var member = field.Member.Body;
        var body = Expression.Equal(member, AdminIdentityExpressions.Parameter(value, member.Type));
        return Expression.Lambda<Func<TUser, bool>>(body, field.Member.Parameters);
    }

    /// <summary>The sort of the query (section 5); every order ends with the ID, so offset pages are stable.</summary>
    private IOrderedQueryable<TUser> Sort(IQueryable<TUser> users, string? sortBy, bool descending)
    {
        var key = sortBy switch
        {
            "display_name" => _settings.DisplayNameSort,
            "email" => Member(nameof(IdentityUser.NormalizedEmail)),
            "created_at" => _settings.CreatedAtExpression,
            not null when _settings.Field(sortBy) is { Field.Sortable: true } field => field.Member,
            _ => null,
        };
        if (key is null)
        {
            key = Member(nameof(IdentityUser.NormalizedUserName));
            descending = sortBy is "display_name" && descending;
        }

        return Order(Order(users, key, descending, then: false), Member(nameof(IdentityUser.Id)), descending: false, then: true);
    }

    private static LambdaExpression Member(string name)
    {
        var user = Expression.Parameter(typeof(TUser), "u");
        return Expression.Lambda(Expression.Property(user, name), user);
    }

    private static IOrderedQueryable<TUser> Order(IQueryable<TUser> users, LambdaExpression key, bool descending, bool then)
    {
        var method = (then, descending) switch
        {
            (false, false) => nameof(Queryable.OrderBy),
            (false, true) => nameof(Queryable.OrderByDescending),
            (true, false) => nameof(Queryable.ThenBy),
            (true, true) => nameof(Queryable.ThenByDescending),
        };
        var call = Expression.Call(typeof(Queryable), method, [typeof(TUser), key.ReturnType], users.Expression, Expression.Quote(key));
        return (IOrderedQueryable<TUser>)users.Provider.CreateQuery<TUser>(call);
    }

    private static async Task<List<TUser>> ToListAsync(IQueryable<TUser> users, CancellationToken cancellationToken) =>
        users.Provider is IAsyncQueryProvider ? await users.ToListAsync(cancellationToken).ConfigureAwait(false) : [.. users];

    private static async Task<long> CountAsync(IQueryable<TUser> users, CancellationToken cancellationToken) =>
        users.Provider is IAsyncQueryProvider ? await users.LongCountAsync(cancellationToken).ConfigureAwait(false) : users.LongCount();
}
