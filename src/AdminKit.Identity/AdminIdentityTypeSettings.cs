using System.Linq.Expressions;

namespace AdminKit;

/// <summary>A field of the user type and the member of the user that holds its value.</summary>
internal sealed class AdminIdentityFieldMap<TUser>
    where TUser : class
{
    private readonly Func<TUser, object?> _get;
    private readonly Func<object, object> _widen;
    private readonly Action<TUser, object?>? _set;

    public AdminIdentityFieldMap(AdminUserField field, LambdaExpression member, Func<object, object> widen)
    {
        Field = field;
        Member = member;
        _widen = widen;
        var user = member.Parameters[0];
        _get = Expression.Lambda<Func<TUser, object?>>(Expression.Convert(member.Body, typeof(object)), user).Compile();
        if (field.Editable)
        {
            // The registration checked that the member of an editable field has a public setter (I4).
            var value = Expression.Parameter(typeof(object), "value");
            _set = Expression.Lambda<Action<TUser, object?>>(Expression.Assign(member.Body, Expression.Convert(value, member.Body.Type)), user, value).Compile();
        }
    }

    public AdminUserField Field { get; }

    /// <summary><c>u =&gt; u.Member</c>.</summary>
    public LambdaExpression Member { get; }

    /// <summary>The value of the field as the value type of its kind (for example an <see cref="int"/> as a <see cref="long"/>).</summary>
    public object? Get(TUser user) => _get(user) is { } value ? _widen(value) : null;

    /// <summary>The name of the member, for example <c>UserName</c>.</summary>
    public string MemberName => ((MemberExpression)Member.Body).Member.Name;

    /// <summary>
    /// Sets a value of the kind's value type on the member (for example a <see cref="long"/> on an
    /// <see cref="int"/> property). False when the field is not editable or the value does not fit
    /// the member type; then nothing is set. <paramref name="changed"/> is true when the value
    /// differs from the old one.
    /// </summary>
    public bool TrySet(TUser user, object? value, out bool changed)
    {
        changed = false;
        if (_set is null || !TryNarrow(Member.Body.Type, value, out var narrowed))
        {
            return false;
        }

        changed = !Equals(_get(user), narrowed);
        if (changed)
        {
            _set(user, narrowed);
        }

        return true;
    }

    private static bool TryNarrow(Type memberType, object? value, out object? result)
    {
        result = null;
        var underlying = Nullable.GetUnderlyingType(memberType);
        if (value is null)
        {
            return underlying is not null || !memberType.IsValueType;
        }

        var type = underlying ?? memberType;
        try
        {
            result = value switch
            {
                _ when type.IsInstanceOfType(value) => value,
                long l when type == typeof(int) => checked((int)l),
                long l when type == typeof(short) => checked((short)l),
                DateTimeOffset d when type == typeof(DateTime) => d.UtcDateTime,
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return false;
        }

        return result is not null;
    }
}

/// <summary>The compiled settings of one Identity user type; a keyed singleton by the type key.</summary>
internal sealed class AdminIdentityTypeSettings<TUser>
    where TUser : class
{
    public required string Key { get; init; }

    /// <summary>The required filter of the type; every query starts with it.</summary>
    public required Expression<Func<TUser, bool>> Filter { get; init; }

    public Func<TUser, string?>? DisplayName { get; init; }

    /// <summary>The sort member of <c>display_name</c> when <see cref="DisplayName"/> is a plain member, else null.</summary>
    public LambdaExpression? DisplayNameSort { get; init; }

    public Expression<Func<TUser, DateTimeOffset?>>? CreatedAtExpression { get; init; }

    public Func<TUser, DateTimeOffset?>? CreatedAt { get; init; }

    public Func<TUser, DateTimeOffset?>? LastSignInAt { get; init; }

    /// <summary>The expression behind <see cref="LastSignInAt"/>, for the database (the stats store).</summary>
    public Expression<Func<TUser, DateTimeOffset?>>? LastSignInAtExpression { get; init; }

    public required IReadOnlyList<AdminIdentityFieldMap<TUser>> Fields { get; init; }

    public Func<IQueryable<TUser>, string, IQueryable<TUser>>? Search { get; init; }

    public bool CountTotal { get; init; } = true;

    public Func<AdminIdentityEmailChangeContext<TUser>, CancellationToken, Task>? SendEmailChangeConfirmation { get; init; }

    public Func<AdminIdentityEmailChangeNoticeContext<TUser>, CancellationToken, Task>? NotifyOldEmail { get; init; }

    public bool SkipOldEmailNotice { get; init; }

    public Func<AdminIdentityPasswordResetContext<TUser>, CancellationToken, Task>? SendPasswordReset { get; init; }

    public Func<AdminIdentityBlockContext<TUser>, CancellationToken, Task>? OnBlockChanged { get; init; }

    /// <summary>The capabilities that the options ask for, before the mask by what the store implements. The start checks use it.</summary>
    public AdminUserCapabilities Wanted { get; init; }

    public AdminIdentityFieldMap<TUser>? Field(string key) =>
        Fields.FirstOrDefault(f => string.Equals(f.Field.Key, key, StringComparison.Ordinal));
}
