using System.Linq.Expressions;

namespace AdminKit;

/// <summary>A field of the user type and the member of the user that holds its value.</summary>
internal sealed class AdminIdentityFieldMap<TUser>
    where TUser : class
{
    private readonly Func<TUser, object?> _get;
    private readonly Func<object, object> _widen;

    public AdminIdentityFieldMap(AdminUserField field, LambdaExpression member, Func<object, object> widen)
    {
        Field = field;
        Member = member;
        _widen = widen;
        var user = member.Parameters[0];
        _get = Expression.Lambda<Func<TUser, object?>>(Expression.Convert(member.Body, typeof(object)), user).Compile();
    }

    public AdminUserField Field { get; }

    /// <summary><c>u =&gt; u.Member</c>.</summary>
    public LambdaExpression Member { get; }

    /// <summary>The value of the field as the value type of its kind (for example an <see cref="int"/> as a <see cref="long"/>).</summary>
    public object? Get(TUser user) => _get(user) is { } value ? _widen(value) : null;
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

    public required IReadOnlyList<AdminIdentityFieldMap<TUser>> Fields { get; init; }

    public Func<IQueryable<TUser>, string, IQueryable<TUser>>? Search { get; init; }

    public bool CountTotal { get; init; } = true;

    /// <summary>The capabilities that the options ask for, before the mask by what the store implements. The start checks use it.</summary>
    public AdminUserCapabilities Wanted { get; init; }

    public AdminIdentityFieldMap<TUser>? Field(string key) =>
        Fields.FirstOrDefault(f => string.Equals(f.Field.Key, key, StringComparison.Ordinal));
}
