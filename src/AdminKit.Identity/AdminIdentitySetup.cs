using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Identity;

namespace AdminKit;

/// <summary>
/// The registration of one Identity user type: the built-in fields, the field mappings, the
/// capability mask and the start checks that need no container (I3 to I7, I10, I12;
/// docs/plans/identity.md, section 10).
/// </summary>
internal static class AdminIdentitySetup<TUser, TKey>
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    /// <summary>The members that the store writes (I12), in addition to the members of the editable fields.</summary>
    private static readonly string[] WrittenMembers =
    [
        nameof(IdentityUser.UserName), nameof(IdentityUser.NormalizedUserName), nameof(IdentityUser.NormalizedEmail),
        nameof(IdentityUser.PhoneNumber), nameof(IdentityUser.PhoneNumberConfirmed), nameof(IdentityUser.LockoutEnabled),
        nameof(IdentityUser.LockoutEnd), nameof(IdentityUser.AccessFailedCount), nameof(IdentityUser.SecurityStamp),
        nameof(IdentityUser.ConcurrencyStamp),
    ];

    /// <summary>
    /// The account-security members that no editable field may write (I4): an admin who sets one
    /// could point a reset to an address of their own, or undo a block or a confirmation (Q7).
    /// <c>UserName</c> and <c>PhoneNumber</c> may be editable: the store sets a new stamp, and a new
    /// phone number is not confirmed.
    /// </summary>
    private static readonly HashSet<string> ProtectedMembers = new(StringComparer.Ordinal)
    {
        nameof(IdentityUser.Id), nameof(IdentityUser.Email), nameof(IdentityUser.NormalizedEmail), nameof(IdentityUser.EmailConfirmed),
        nameof(IdentityUser.PhoneNumberConfirmed), nameof(IdentityUser.PasswordHash), nameof(IdentityUser.SecurityStamp),
        nameof(IdentityUser.ConcurrencyStamp), nameof(IdentityUser.TwoFactorEnabled), nameof(IdentityUser.LockoutEnabled),
        nameof(IdentityUser.LockoutEnd), nameof(IdentityUser.AccessFailedCount), nameof(IdentityUser.NormalizedUserName),
    };

    /// <summary>The built-in field keys and their members.</summary>
    private static readonly Dictionary<string, string> BuiltInMembers = new(StringComparer.Ordinal)
    {
        ["user_name"] = nameof(IdentityUser.UserName),
        ["phone_number"] = nameof(IdentityUser.PhoneNumber),
        ["phone_number_confirmed"] = nameof(IdentityUser.PhoneNumberConfirmed),
        ["two_factor_enabled"] = nameof(IdentityUser.TwoFactorEnabled),
        ["lockout_end"] = nameof(IdentityUser.LockoutEnd),
        ["access_failed_count"] = nameof(IdentityUser.AccessFailedCount),
    };

    /// <summary>The built-in Identity fields, added to the type before the configure callback runs (section 6).</summary>
    public static IEnumerable<AdminUserField> BuiltInFields() =>
    [
        new() { Key = "user_name", Label = AdminIdentityStrings.FieldLabel("user_name"), Kind = AdminUserFieldKind.Text, MaxLength = 256, Required = true, Editable = true, ShowInList = true },
        new() { Key = "phone_number", Label = AdminIdentityStrings.FieldLabel("phone_number"), Kind = AdminUserFieldKind.Phone, MaxLength = 256 },
        new() { Key = "phone_number_confirmed", Label = AdminIdentityStrings.FieldLabel("phone_number_confirmed"), Kind = AdminUserFieldKind.Boolean, Filterable = true, AuditValues = true },
        new() { Key = "two_factor_enabled", Label = AdminIdentityStrings.FieldLabel("two_factor_enabled"), Kind = AdminUserFieldKind.Boolean, Filterable = true, AuditValues = true },
        new() { Key = "lockout_end", Label = AdminIdentityStrings.FieldLabel("lockout_end"), Kind = AdminUserFieldKind.DateTime, AuditValues = true },
        new() { Key = "access_failed_count", Label = AdminIdentityStrings.FieldLabel("access_failed_count"), Kind = AdminUserFieldKind.WholeNumber, AuditValues = true },
    ];

    /// <summary>Compiles the options; the check errors go to <paramref name="errors"/>.</summary>
    public static AdminIdentityTypeSettings<TUser> Compile(
        string key, Expression<Func<TUser, bool>> filter, AdminIdentityUserOptions<TUser> options, List<string> errors)
    {
        // I7.
        if (options.Type.NotifiesOldEmail)
        {
            errors.Add("Type.NotifiesOldEmail is set by hand. Set NotifyOldEmail instead; it sets NotifiesOldEmail.");
        }

        var fields = MapFields(options, errors);
        var wanted = Capabilities(options, errors);
        CheckFilter(filter, fields, errors);

        return new AdminIdentityTypeSettings<TUser>
        {
            Key = key,
            Filter = filter,
            DisplayName = options.DisplayName?.Compile(),
            // Only a member that can be a column is a SQL sort key; a computed property is not.
            DisplayNameSort = options.DisplayName is { } displayName && AdminIdentityExpressions.PlainMember(displayName) is { } member && IsColumn(member.Member)
                ? AdminIdentityExpressions.Lambda(typeof(TUser), member)
                : null,
            CreatedAtExpression = options.CreatedAt,
            CreatedAt = options.CreatedAt?.Compile(),
            LastSignInAt = options.LastSignInAt?.Compile(),
            LastSignInAtExpression = options.LastSignInAt,
            Fields = fields,
            Search = options.Search,
            CountTotal = options.CountTotal,
            SendEmailChangeConfirmation = options.SendEmailChangeConfirmation,
            NotifyOldEmail = options.NotifyOldEmail,
            SkipOldEmailNotice = options.SkipOldEmailNotice,
            SendPasswordReset = options.SendPasswordReset,
            OnBlockChanged = options.OnBlockChanged,
            Wanted = wanted,
        };
    }

    // I3, I4, I5.
    private static List<AdminIdentityFieldMap<TUser>> MapFields(AdminIdentityUserOptions<TUser> options, List<string> errors)
    {
        errors.AddRange(options.MappingErrors);
        var declared = options.Type.Fields.Where(f => f?.Key is not null).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var mapped in options.Mappings.Keys.Where(k => !declared.Contains(k)))
        {
            errors.Add($"MapField(\"{mapped}\"): Type.Fields has no field with this key. Add the field first.");
        }

        var maps = new List<AdminIdentityFieldMap<TUser>>();
        foreach (var field in options.Type.Fields)
        {
            if (field?.Key is null)
            {
                continue; // The AdminKit start checks report it.
            }

            LambdaExpression? lambda = null;
            if (options.Mappings.TryGetValue(field.Key, out var mapping))
            {
                lambda = mapping;
            }
            else if (BuiltInMembers.TryGetValue(field.Key, out var builtIn))
            {
                var user = Expression.Parameter(typeof(TUser), "u");
                lambda = Expression.Lambda(Expression.PropertyOrField(user, builtIn), user);
            }

            if (lambda is null)
            {
                errors.Add($"The field '{field.Key}' has no mapping. Call MapField(\"{field.Key}\", u => u.Property).");
                continue;
            }

            if (AdminIdentityExpressions.PlainMember(lambda) is not { } member)
            {
                errors.Add($"The field '{field.Key}': the mapping must be a plain member access on the user (u => u.Property).");
                continue;
            }

            if (field.Editable && ProtectedMembers.Contains(member.Member.Name))
            {
                errors.Add($"The field '{field.Key}' is editable, but {member.Member.Name} is an account-security member that an admin must not set. Make the field read-only.");
                continue;
            }

            if (field.Editable && !IsSettable(member.Member))
            {
                errors.Add($"The field '{field.Key}' is editable, but {member.Member.Name} has no public setter.");
                continue;
            }

            if ((field.Sortable || field.Filterable) && !IsColumn(member.Member))
            {
                errors.Add($"The field '{field.Key}' is sortable or filterable, but {member.Member.Name} is a computed property (no setter), which the database cannot sort or filter. Map a stored property, or turn Sortable and Filterable off.");
                continue;
            }

            var memberType = member.Type;
            if (Widen(field.Kind, memberType) is not { } widen)
            {
                errors.Add($"The field '{field.Key}': {member.Member.Name} is a {memberType.Name}, which does not fit the kind {field.Kind}.");
                continue;
            }

            maps.Add(new AdminIdentityFieldMap<TUser>(field, AdminIdentityExpressions.Lambda(typeof(TUser), member), widen));
        }

        return maps;
    }

    // I6, I10 and the capability mask (section 10).
    private static AdminUserCapabilities Capabilities(AdminIdentityUserOptions<TUser> options, List<string> errors)
    {
        var requested = options.Type.Capabilities;
        var emailSender = options.SendEmailChangeConfirmation is not null;
        var notice = options.NotifyOldEmail is not null || options.SkipOldEmailNotice;
        var resetSender = options.SendPasswordReset is not null;

        if (requested is { } r && r.HasFlag(AdminUserCapabilities.ChangeEmail) && !emailSender)
        {
            errors.Add("Type.Capabilities has ChangeEmail, but SendEmailChangeConfirmation is not set.");
        }

        if (requested is { } r2 && r2.HasFlag(AdminUserCapabilities.ResetPassword) && !resetSender)
        {
            errors.Add("Type.Capabilities has ResetPassword, but SendPasswordReset is not set.");
        }

        var emailOn = emailSender && (requested is null || requested.Value.HasFlag(AdminUserCapabilities.ChangeEmail));
        if (emailOn && !notice)
        {
            errors.Add("ChangeEmail is on without NotifyOldEmail. Set NotifyOldEmail, or set SkipOldEmailNotice = true to opt out.");
        }

        var wanted = AdminUserCapabilities.EditProfile | AdminUserCapabilities.Block;
        if (emailSender && notice)
        {
            wanted |= AdminUserCapabilities.ChangeEmail;
        }

        if (resetSender)
        {
            wanted |= AdminUserCapabilities.ResetPassword;
        }

        return requested is { } mask ? wanted & mask : wanted;
    }

    // I12.
    private static void CheckFilter(Expression<Func<TUser, bool>> filter, List<AdminIdentityFieldMap<TUser>> fields, List<string> errors)
    {
        var written = new HashSet<string>(WrittenMembers, StringComparer.Ordinal);
        foreach (var field in fields.Where(f => f.Field.Editable))
        {
            written.Add(((MemberExpression)field.Member.Body).Member.Name);
        }

        var members = AdminIdentityExpressions.MembersRead(filter);
        if (members.Contains(AdminIdentityExpressions.UnknownMember))
        {
            errors.Add("The filter calls EF.Property with a name that is not a constant, so AdminKit cannot check which member it reads. Use a constant name or a member access.");
        }

        var read = members.Where(written.Contains).Order(StringComparer.Ordinal).ToList();
        if (read.Count > 0)
        {
            errors.Add($"The filter reads {string.Join(", ", read)}, which the store writes, so a change could move a user out of its type. Filter on a member that the store does not write (make the field read-only).");
        }
    }

    /// <summary>True when EF Core can map the member to a column: a field, or a property with a setter of any visibility.</summary>
    private static bool IsColumn(MemberInfo member) => member switch
    {
        PropertyInfo property => property.SetMethod is not null,
        FieldInfo => true,
        _ => false,
    };

    private static bool IsSettable(MemberInfo member) => member switch
    {
        PropertyInfo property => property.SetMethod is { IsPublic: true },
        FieldInfo field => field.IsPublic && !field.IsInitOnly,
        _ => false,
    };

    /// <summary>The conversion of a member value to the value type of the kind, or null when the member type does not fit.</summary>
    private static Func<object, object>? Widen(AdminUserFieldKind kind, Type memberType)
    {
        var type = Nullable.GetUnderlyingType(memberType) ?? memberType;
        return kind switch
        {
            AdminUserFieldKind.Text or AdminUserFieldKind.MultilineText or AdminUserFieldKind.Phone or AdminUserFieldKind.Url or AdminUserFieldKind.Choice
                when type == typeof(string) => v => v,
            AdminUserFieldKind.Boolean when type == typeof(bool) => v => v,
            AdminUserFieldKind.WholeNumber when type == typeof(long) => v => v,
            AdminUserFieldKind.WholeNumber when type == typeof(int) => v => (long)(int)v,
            AdminUserFieldKind.WholeNumber when type == typeof(short) => v => (long)(short)v,
            AdminUserFieldKind.DecimalNumber when type == typeof(decimal) => v => v,
            AdminUserFieldKind.Date when type == typeof(DateOnly) => v => v,
            AdminUserFieldKind.DateTime when type == typeof(DateTimeOffset) => v => v,
            AdminUserFieldKind.DateTime when type == typeof(DateTime) => v => new DateTimeOffset(DateTime.SpecifyKind((DateTime)v, DateTimeKind.Utc)),
            _ => null,
        };
    }
}
