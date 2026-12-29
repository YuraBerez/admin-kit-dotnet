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
internal sealed class AdminIdentityUserStore<TUser, TKey> : IAdminUserProfileStore, IAdminUserEmailStore, IAdminUserPasswordStore, IAdminUserBlockStore, IAdminUserStatsStore
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    /// <summary>The capability interfaces that this store implements; the registration masks the capabilities with it.</summary>
    public const AdminUserCapabilities Implemented =
        AdminUserCapabilities.EditProfile | AdminUserCapabilities.ChangeEmail | AdminUserCapabilities.ResetPassword | AdminUserCapabilities.Block;

    /// <summary>A lockout that ends on or after this time is a block, not a lockout after failed sign-ins (section 9).</summary>
    public static readonly DateTimeOffset BlockedFrom = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly Expression<Func<TUser, bool>> BlockedPredicate =
        u => u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd >= BlockedFrom;

    private static readonly Expression<Func<TUser, bool>> NotBlockedPredicate =
        u => !(u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd >= BlockedFrom);

    private static readonly Expression<Func<TUser, bool>> UnconfirmedEmailPredicate =
        u => u.Email != null && !u.EmailConfirmed;

    private const int MaxStatsDays = 62;
    private const int RangeSlots = 16;
    private const int MaxLatest = 50;

    private readonly UserManager<TUser> _userManager;
    private readonly AdminIdentityTypeSettings<TUser> _settings;
    private readonly IServiceProvider _services;

    public AdminIdentityUserStore([ServiceKey] string key, UserManager<TUser> userManager, IServiceProvider services)
    {
        _userManager = userManager;
        _services = services;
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

        var items = Summaries(rows);

        return new AdminUserList { Items = items, TotalCount = total, HasMore = hasMore };
    }

    // Stats (docs/plans/user-stats.md): every query starts from BaseQuery, so the type filter applies.
    // A part without its mapped expression throws NotSupportedException.

    public AdminUserStatsParts Supported =>
        AdminUserStatsParts.Blocked | AdminUserStatsParts.EmailConfirmation
        | (_settings.CreatedAtExpression is null ? AdminUserStatsParts.None : AdminUserStatsParts.Created)
        | (_settings.LastSignInAtExpression is null ? AdminUserStatsParts.None : AdminUserStatsParts.LastSignIn);

    public async Task<long> CountCreatedAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var created = Part(_settings.CreatedAtExpression, AdminUserStatsParts.Created);
        cancellationToken.ThrowIfCancellationRequested();
        return await CountAsync(BaseQuery().Where(InRange(created, since, before)), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<long>> CountCreatedRangesAsync(IReadOnlyList<AdminTimeRange> ranges, CancellationToken cancellationToken) =>
        await CountRangesAsync(Part(_settings.CreatedAtExpression, AdminUserStatsParts.Created), ranges, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<long>> CountActiveRangesAsync(IReadOnlyList<AdminTimeRange> ranges, CancellationToken cancellationToken) =>
        await CountRangesAsync(Part(_settings.LastSignInAtExpression, AdminUserStatsParts.LastSignIn), ranges, cancellationToken).ConfigureAwait(false);

    public async Task<long> CountActiveAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var lastSignIn = Part(_settings.LastSignInAtExpression, AdminUserStatsParts.LastSignIn);
        cancellationToken.ThrowIfCancellationRequested();
        return await CountAsync(BaseQuery().Where(InRange(lastSignIn, since, before)), cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> CountBlockedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await CountAsync(BaseQuery().Where(BlockedPredicate), cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> CountUnconfirmedEmailAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await CountAsync(BaseQuery().Where(UnconfirmedEmailPredicate), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AdminDayCount>> CountCreatedPerDayAsync(DateOnly firstDay, int days, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, MaxStatsDays);
        var created = Part(_settings.CreatedAtExpression, AdminUserStatsParts.Created);
        cancellationToken.ThrowIfCancellationRequested();

        // One query projects only the creation time. C# puts each time in its day, so memory is O(days)
        // and the SQL has no time zone function (they differ on PostgreSQL, SQL Server and SQLite).
        var since = StartOfDay(firstDay, zone);
        var before = StartOfDay(firstDay.AddDays(days), zone);
        var dates = BaseQuery().Where(InRange(created, since, before)).Select(created);
        var counts = new long[days];
        void Add(DateTimeOffset? date)
        {
            if (date is { } value)
            {
                var index = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, zone).DateTime).DayNumber - firstDay.DayNumber;
                if ((uint)index < (uint)days)
                {
                    counts[index]++;
                }
            }
        }

        if (dates.Provider is IAsyncQueryProvider)
        {
            await foreach (var date in dates.AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                Add(date);
            }
        }
        else
        {
            foreach (var date in dates)
            {
                Add(date);
            }
        }

        return [.. counts.Select((count, i) => new AdminDayCount(firstDay.AddDays(i), count))];
    }

    public async Task<IReadOnlyList<AdminUserSummary>> LatestCreatedAsync(int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxLatest);
        var created = Part(_settings.CreatedAtExpression, AdminUserStatsParts.Created);
        cancellationToken.ThrowIfCancellationRequested();

        var users = BaseQuery().Where(NotNull(created));
        var page = Order(Order(users, created, descending: true, then: false), Member(nameof(IdentityUser.Id)), descending: true, then: true).Take(count);
        return Summaries(await ToListAsync(page, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// One query for many ranges: <c>SELECT COUNT(*) FILTER (WHERE in range 1), COUNT(*) FILTER (...), ...</c>
    /// (a conditional aggregate), so the table is read once for up to <see cref="RangeSlots"/> ranges.
    /// </summary>
    private async Task<IReadOnlyList<long>> CountRangesAsync(Expression<Func<TUser, DateTimeOffset?>> member, IReadOnlyList<AdminTimeRange> ranges, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        var counts = new List<long>(ranges.Count);
        for (var offset = 0; offset < ranges.Count; offset += RangeSlots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = ranges.Skip(offset).Take(RangeSlots).ToList();
            var group = Expression.Parameter(typeof(IGrouping<int, TUser>), "g");
            var count = typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.Count) && m.GetParameters().Length == 2).MakeGenericMethod(typeof(TUser));
            var bindings = chunk.Select((range, i) => (MemberBinding)Expression.Bind(
                typeof(RangeCounts).GetProperty(RangeCounts.Slot(i))!,
                Expression.Convert(Expression.Call(count, group, InRange(member, range.Since, range.Before)), typeof(long))));
            var select = Expression.Lambda<Func<IGrouping<int, TUser>, RangeCounts>>(Expression.MemberInit(Expression.New(typeof(RangeCounts)), bindings), group);

            // GroupBy on a constant key: the aggregates of the one group are the conditional counts. An empty table has no group.
            var query = BaseQuery().GroupBy(_ => 1).Select(select);
            var row = query.Provider is IAsyncQueryProvider
                ? await query.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                : query.FirstOrDefault();
            for (var i = 0; i < chunk.Count; i++)
            {
                counts.Add(row is null ? 0 : row.Get(i));
            }
        }

        return counts;
    }

    /// <summary>The mapped expression of a stats part, or <see cref="NotSupportedException"/> when the options map none.</summary>
    private static Expression<Func<TUser, DateTimeOffset?>> Part(Expression<Func<TUser, DateTimeOffset?>>? expression, AdminUserStatsParts part) =>
        expression ?? throw new NotSupportedException($"The stats part '{part}' is not supported: the user type has no mapped expression for it.");

    /// <summary><c>since &lt;= member &amp;&amp; member &lt; before</c>; a null date is not in the range.</summary>
    private static Expression<Func<TUser, bool>> InRange(Expression<Func<TUser, DateTimeOffset?>> member, DateTimeOffset since, DateTimeOffset before)
    {
        var body = Expression.AndAlso(
            Expression.GreaterThanOrEqual(member.Body, AdminIdentityExpressions.Parameter(since, typeof(DateTimeOffset?))),
            Expression.LessThan(member.Body, AdminIdentityExpressions.Parameter(before, typeof(DateTimeOffset?))));
        return Expression.Lambda<Func<TUser, bool>>(body, member.Parameters);
    }

    private static Expression<Func<TUser, bool>> NotNull(Expression<Func<TUser, DateTimeOffset?>> member) =>
        Expression.Lambda<Func<TUser, bool>>(Expression.NotEqual(member.Body, Expression.Constant(null, typeof(DateTimeOffset?))), member.Parameters);

    /// <summary>The first instant of <paramref name="day"/> in <paramref name="zone"/> (the first valid time when midnight does not exist; the earlier one when it happens twice).</summary>
    private static DateTimeOffset StartOfDay(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private List<AdminUserSummary> Summaries(IEnumerable<TUser> users)
    {
        var listFields = _settings.Fields.Where(f => f.Field.ShowInList).ToList();
        return [.. users.Select(u => new AdminUserSummary
        {
            Id = AdminIdentityKey<TKey>.Format(u.Id),
            DisplayName = DisplayName(u),
            Email = u.Email,
            IsBlocked = IsBlocked(u),
            CreatedAt = _settings.CreatedAt?.Invoke(u),
            Values = listFields.ToDictionary(f => f.Field.Key, f => f.Get(u), StringComparer.Ordinal),
        })];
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

    // Writes (section 7): lookup through the filter, checks, change, one save, callbacks. UserManager
    // takes no cancellation token, so every step checks the token first; nothing checks it after the
    // save. No write logs, returns or throws a token.

    public async Task<AdminUserResult> UpdateProfileAsync(AdminUserProfileChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        cancellationToken.ThrowIfCancellationRequested();
        var user = await FindUserAsync(change.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminUserResult.NotFound();
        }

        if (change.Version is not null && !string.Equals(change.Version, user.ConcurrencyStamp, StringComparison.Ordinal))
        {
            return AdminUserResult.Conflict();
        }

        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var newStamp = false;
        foreach (var (key, value) in change.Changes)
        {
            if (_settings.Field(key) is not { Field.Editable: true } field)
            {
                errors[key] = AdminIdentityStrings.FieldNotEditable;
            }
            else if (!field.TrySet(user, value, out var changed))
            {
                errors[key] = AdminIdentityStrings.FieldType;
            }
            else if (changed && field.MemberName is nameof(IdentityUser.UserName))
            {
                newStamp = true;
            }
            else if (changed && field.MemberName is nameof(IdentityUser.PhoneNumber))
            {
                // A new number is not confirmed: a reset can go only to a number that the user confirmed (Q7).
                user.PhoneNumberConfirmed = false;
                newStamp = true;
            }
        }

        if (errors.Count > 0)
        {
            return AdminUserResult.Invalid(errors); // Nothing is saved: the scope ends with the call.
        }

        // One save: UpdateUserAsync runs the validators, the normalized names and the concurrency check.
        cancellationToken.ThrowIfCancellationRequested();
        var result = newStamp && _userManager.SupportsUserSecurityStamp
            ? await _userManager.UpdateSecurityStampAsync(user).ConfigureAwait(false)
            : await _userManager.UpdateAsync(user).ConfigureAwait(false);
        return Map(result);
    }

    public async Task<AdminUserResult> RequestEmailChangeAsync(AdminUserEmailChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var send = _settings.SendEmailChangeConfirmation
            ?? throw new InvalidOperationException($"The user type '{_settings.Key}' has no SendEmailChangeConfirmation.");
        cancellationToken.ThrowIfCancellationRequested();
        var user = await FindUserAsync(change.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminUserResult.NotFound();
        }

        var newEmail = change.NewEmail;
        if (user.Email is { } current && string.Equals(_userManager.NormalizeEmail(current), _userManager.NormalizeEmail(newEmail), StringComparison.Ordinal))
        {
            return AdminUserResult.Conflict(AdminIdentityStrings.EmailSame);
        }

        // An email is unique in the Identity table, so the lookup is on all users of TUser. The
        // result does not say which user or type has the address.
        if (_userManager.Options.User.RequireUniqueEmail)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await _userManager.FindByEmailAsync(newEmail).ConfigureAwait(false) is not null)
            {
                return AdminUserResult.Conflict(AdminIdentityStrings.EmailInUse);
            }
        }

        // Nothing is saved: the email changes when the user opens the link and the host calls ChangeEmailAsync.
        cancellationToken.ThrowIfCancellationRequested();
        var token = await _userManager.GenerateChangeEmailTokenAsync(user, newEmail).ConfigureAwait(false);
        await InvokeAsync(
            nameof(AdminIdentityUserOptions<TUser>.SendEmailChangeConfirmation),
            ct => send(new AdminIdentityEmailChangeContext<TUser> { Services = _services, User = user, NewEmail = newEmail, Token = token }, ct),
            cancellationToken).ConfigureAwait(false);

        // No token check between the two callbacks: a sent confirmation is always followed by the notice.
        if (_settings.NotifyOldEmail is { } notify && !_settings.SkipOldEmailNotice && !string.IsNullOrEmpty(user.Email))
        {
            var oldEmail = user.Email;
            await InvokeAsync(
                nameof(AdminIdentityUserOptions<TUser>.NotifyOldEmail),
                ct => notify(new AdminIdentityEmailChangeNoticeContext<TUser> { Services = _services, User = user, OldEmail = oldEmail, NewEmail = newEmail }, ct),
                cancellationToken).ConfigureAwait(false);
        }

        return AdminUserResult.Success();
    }

    public async Task<AdminUserResult> SendPasswordResetAsync(AdminUserPasswordReset request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var send = _settings.SendPasswordReset
            ?? throw new InvalidOperationException($"The user type '{_settings.Key}' has no SendPasswordReset.");
        cancellationToken.ThrowIfCancellationRequested();
        var user = await FindUserAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminUserResult.NotFound();
        }

        // Only a confirmed address: an admin cannot set an address or a confirmation (Q7), so an
        // admin cannot point a reset to an address of their own.
        var email = user.EmailConfirmed && !string.IsNullOrEmpty(user.Email) ? user.Email : null;
        var phone = user.PhoneNumberConfirmed && !string.IsNullOrEmpty(user.PhoneNumber) ? user.PhoneNumber : null;
        if (email is null && phone is null)
        {
            return AdminUserResult.Rejected(AdminIdentityStrings.ResetNoAddress);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var token = await _userManager.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false);
        await InvokeAsync(
            nameof(AdminIdentityUserOptions<TUser>.SendPasswordReset),
            ct => send(new AdminIdentityPasswordResetContext<TUser> { Services = _services, User = user, Token = token, ConfirmedEmail = email, ConfirmedPhoneNumber = phone }, ct),
            cancellationToken).ConfigureAwait(false);
        return AdminUserResult.Success();
    }

    public async Task<AdminUserResult> SetBlockedAsync(AdminUserBlockChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        cancellationToken.ThrowIfCancellationRequested();
        var user = await FindUserAsync(change.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AdminUserResult.NotFound();
        }

        if (IsBlocked(user) == change.Blocked)
        {
            return AdminUserResult.Conflict(); // Already blocked, or not blocked.
        }

        if (change.Blocked)
        {
            // Without LockoutEnabled, SignInManager ignores LockoutEnd.
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.MaxValue;
        }
        else
        {
            // LockoutEnabled stays true (Q9).
            user.LockoutEnd = null;
            user.AccessFailedCount = 0;
        }

        // One save; the new stamp makes the host's stamp validation refuse the old cookies.
        cancellationToken.ThrowIfCancellationRequested();
        var result = Map(await _userManager.UpdateSecurityStampAsync(user).ConfigureAwait(false));
        if (result.Succeeded && _settings.OnBlockChanged is { } onChanged)
        {
            // The block is saved even when the callback throws; the callback must be idempotent.
            await InvokeAsync(
                nameof(AdminIdentityUserOptions<TUser>.OnBlockChanged),
                ct => onChanged(new AdminIdentityBlockContext<TUser> { Services = _services, User = user, Blocked = change.Blocked }, ct),
                cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Runs a host callback. Any exception becomes an <see cref="AdminIdentityCallbackException"/>
    /// without the original text, inner exception or data (they can hold the token). A cancel of the
    /// call's own token goes out as it is.
    /// </summary>
    private static async Task InvokeAsync(string callbackName, Func<CancellationToken, Task> callback, CancellationToken cancellationToken)
    {
        try
        {
            await (callback(cancellationToken) ?? Task.CompletedTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AdminIdentityCallbackException(callbackName, ex.GetType().FullName ?? ex.GetType().Name);
        }
    }

    /// <summary>The result of a failed Identity save (section 8). A description can name the user, so it goes only to <see cref="AdminUserResult.Message"/>.</summary>
    private static AdminUserResult Map(IdentityResult result)
    {
        if (result.Succeeded)
        {
            return AdminUserResult.Success();
        }

        var errors = result.Errors.ToList();
        if (errors.Exists(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)))
        {
            return AdminUserResult.Conflict();
        }

        if (errors.Exists(e => e.Code == nameof(IdentityErrorDescriber.DuplicateEmail)))
        {
            return AdminUserResult.Conflict(AdminIdentityStrings.EmailInUse);
        }

        var fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var error in errors)
        {
            if (error.Code == nameof(IdentityErrorDescriber.DuplicateUserName))
            {
                fieldErrors["user_name"] = AdminIdentityStrings.UserNameDuplicate;
            }
            else if (error.Code == nameof(IdentityErrorDescriber.InvalidUserName))
            {
                fieldErrors["user_name"] = AdminIdentityStrings.UserNameInvalid;
            }
        }

        if (fieldErrors.Count > 0)
        {
            return AdminUserResult.Invalid(fieldErrors);
        }

        var message = string.Join(" ", errors.Select(e => string.IsNullOrWhiteSpace(e.Description) ? e.Code : e.Description).Where(t => !string.IsNullOrWhiteSpace(t)));
        return AdminUserResult.Rejected(message.Length > 0 ? message : nameof(IdentityResult.Failed));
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
