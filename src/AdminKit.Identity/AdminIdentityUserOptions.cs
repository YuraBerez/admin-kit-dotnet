using System.Linq.Expressions;

namespace AdminKit;

/// <summary>
/// The options of one app user type over ASP.NET Core Identity, set in the <c>configure</c>
/// callback of <see cref="AdminKitBuilderIdentityExtensions.AddIdentityUsers{TUser}"/>.
/// </summary>
/// <typeparam name="TUser">The Identity user class.</typeparam>
public sealed class AdminIdentityUserOptions<TUser>
    where TUser : class
{
    private readonly Dictionary<string, LambdaExpression> _mappings = new(StringComparer.Ordinal);
    private readonly List<string> _mappingErrors = [];

    internal AdminIdentityUserOptions(AdminUserTypeOptions type)
    {
        Type = type;
    }

    /// <summary>
    /// The options of this user type (display name, fields, capabilities, icon, order, store
    /// timeout, strings). The built-in Identity fields are already in
    /// <see cref="AdminUserTypeOptions.Fields"/>; remove or replace them here. Do not set
    /// <see cref="AdminUserTypeOptions.NotifiesOldEmail"/>: it comes from <see cref="NotifyOldEmail"/>.
    /// </summary>
    public AdminUserTypeOptions Type { get; }

    /// <summary>
    /// The display name of a user. Null (default): the user name, else the email, else the ID. The
    /// list sorts <c>display_name</c> by this member only when it is a plain member that the
    /// database stores (a field, or a property with a setter). A computed property (for example
    /// <c>u =&gt; u.FullName</c> with only a getter) shows as the name, and the sort uses the
    /// normalized user name.
    /// </summary>
    public Expression<Func<TUser, string?>>? DisplayName { get; set; }

    /// <summary>A property of the user for the built-in "created at" value, or null (Identity has none).</summary>
    public Expression<Func<TUser, DateTimeOffset?>>? CreatedAt { get; set; }

    /// <summary>A property of the user for the built-in "last sign-in" value, or null (Identity has none).</summary>
    public Expression<Func<TUser, DateTimeOffset?>>? LastSignInAt { get; set; }

    /// <summary>
    /// Replaces the default search (a prefix of the user name or the email, or the exact ID). It
    /// gets the query of the users of this type and the trimmed search text. The store applies the
    /// filter of the type again to the query that it returns.
    /// </summary>
    public Func<IQueryable<TUser>, string, IQueryable<TUser>>? Search { get; set; }

    /// <summary>
    /// True (default): the list shows the count of all matching users. False: no count query; the
    /// list pages with one extra row (for a large table).
    /// </summary>
    public bool CountTotal { get; set; } = true;

    /// <summary>
    /// Sends the email change confirmation to the new address. Required for the capability
    /// <see cref="AdminUserCapabilities.ChangeEmail"/>.
    /// </summary>
    public Func<AdminIdentityEmailChangeContext<TUser>, CancellationToken, Task>? SendEmailChangeConfirmation { get; set; }

    /// <summary>
    /// Tells the old address that an email change was requested. Required for the capability
    /// <see cref="AdminUserCapabilities.ChangeEmail"/> unless <see cref="SkipOldEmailNotice"/> is true.
    /// It sets <see cref="AdminUserTypeOptions.NotifiesOldEmail"/>.
    /// </summary>
    public Func<AdminIdentityEmailChangeNoticeContext<TUser>, CancellationToken, Task>? NotifyOldEmail { get; set; }

    /// <summary>True: the email change is offered without <see cref="NotifyOldEmail"/>. An explicit opt-out.</summary>
    public bool SkipOldEmailNotice { get; set; }

    /// <summary>
    /// Sends the password reset message to a confirmed address of the user. Required for the
    /// capability <see cref="AdminUserCapabilities.ResetPassword"/>.
    /// </summary>
    public Func<AdminIdentityPasswordResetContext<TUser>, CancellationToken, Task>? SendPasswordReset { get; set; }

    /// <summary>Optional: runs after a block or an unblock was saved (for example to revoke refresh tokens). It must be idempotent.</summary>
    public Func<AdminIdentityBlockContext<TUser>, CancellationToken, Task>? OnBlockChanged { get; set; }

    internal IReadOnlyDictionary<string, LambdaExpression> Mappings => _mappings;

    internal IReadOnlyList<string> MappingErrors => _mappingErrors;

    /// <summary>
    /// Maps a field of <see cref="AdminUserTypeOptions.Fields"/> to a property of the user. The
    /// mapping is a plain member access (<c>u =&gt; u.Country</c>); an editable field needs a
    /// public setter, and the filter of the type must not read it. A sortable or filterable field
    /// needs a member that the database stores (a field, or a property with a setter), not a
    /// computed property.
    /// </summary>
    /// <typeparam name="TValue">The member type; it must fit the field kind.</typeparam>
    /// <param name="fieldKey">The field key.</param>
    /// <param name="property">The member.</param>
    /// <returns>These options.</returns>
    public AdminIdentityUserOptions<TUser> MapField<TValue>(string fieldKey, Expression<Func<TUser, TValue>> property)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);
        ArgumentNullException.ThrowIfNull(property);
        if (!_mappings.TryAdd(fieldKey, property))
        {
            _mappingErrors.Add($"MapField(\"{fieldKey}\") is called twice. Map a field once.");
        }

        return this;
    }
}
