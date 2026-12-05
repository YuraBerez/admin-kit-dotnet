using System.Collections.Frozen;
using System.Text.RegularExpressions;
using AdminKit.Modules;

namespace AdminKit.Users;

/// <summary>
/// The registered app user types, frozen with the module catalog. It checks the start rules V20 to
/// V26 and the V17 extension (the user type of a user tab or an action is registered; docs/plans/users.md,
/// section 4); <see cref="Errors"/> goes to the options validation.
/// </summary>
internal sealed partial class AdminUserTypeCatalog
{
    /// <summary>The ID of the built-in module that owns the user types.</summary>
    public const string ModuleId = "users";

    public const int MaxKeyLength = 40;

    public const int MaxFieldKeyLength = 50;

    public const int DefaultMaxLength = 200;

    public const int MaxMaxLength = 4000;

    public static readonly TimeSpan MinStoreTimeout = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan MaxStoreTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The timeout of a field <see cref="AdminUserField.Pattern"/>.</summary>
    public static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>The audit target types of AdminKit itself; a user type key is an audit target type too.</summary>
    public static readonly FrozenSet<string> ReservedKeys = new[] { "admin", "role", "token", "invitation", "audit" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The keys of the built-in values of a user.</summary>
    public static readonly FrozenSet<string> ReservedFieldKeys = new[] { "id", "display_name", "email", "blocked", "created_at", "last_sign_in_at" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The sort keys of the built-in values.</summary>
    public static readonly FrozenSet<string> BuiltInSortKeys = new[] { "display_name", "email", "created_at" }.ToFrozenSet(StringComparer.Ordinal);

    private readonly FrozenDictionary<string, AdminUserType> _byKey;

    private AdminUserTypeCatalog(IReadOnlyList<AdminUserType> types, IReadOnlyList<string> errors)
    {
        Types = types;
        Errors = errors;
        _byKey = types.ToFrozenDictionary(t => t.Key, StringComparer.Ordinal);
    }

    /// <summary>The user types with a valid, unique key, in registration order.</summary>
    public IReadOnlyList<AdminUserType> Types { get; }

    public IReadOnlyList<string> Errors { get; }

    /// <summary>The user type with exactly this key (ordinal, case-sensitive), or null.</summary>
    public AdminUserType? Find(string? key) => key is not null && _byKey.TryGetValue(key, out var type) ? type : null;

    public static bool IsValidKey(string? key) => key is { Length: > 0 and <= MaxKeyLength } && IdPattern().IsMatch(key);

    /// <param name="registered">The user types of the <c>AddUserStore</c> calls.</param>
    /// <param name="tabs">The user tabs of the module catalog (V17: a tab for one user type names a registered type).</param>
    /// <param name="actions">The actions of the module catalog (V17: an action for one user type names a registered type).</param>
    public static AdminUserTypeCatalog Build(IEnumerable<AdminUserType> registered, IEnumerable<AdminUserTabEntry>? tabs = null, IEnumerable<AdminActionEntry>? actions = null)
    {
        ArgumentNullException.ThrowIfNull(registered);
        var errors = new List<string>();
        var types = new List<AdminUserType>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in registered)
        {
            // V20, V21.
            if (!IsValidKey(type.Key))
            {
                errors.Add($"{type.Name}: the key is not valid. Use ^[a-z][a-z0-9_]*$, 1 to {MaxKeyLength} characters.");
            }
            else if (ReservedKeys.Contains(type.Key))
            {
                errors.Add($"{type.Name}: the key '{type.Key}' is reserved by AdminKit (an audit target type). Use another key.");
            }
            else if (!keys.Add(type.Key))
            {
                errors.Add($"{type.Name}: the key '{type.Key}' is already registered. Register a user type once.");
            }
            else
            {
                types.Add(type);
            }

            // V22.
            if (string.IsNullOrWhiteSpace(type.DisplayName))
            {
                errors.Add($"{type.Name}: DisplayName is empty.");
            }

            // V23.
            if (type.Requested is { } requested && (requested & ~type.Implemented) is var missing and not AdminUserCapabilities.None)
            {
                errors.Add($"{type.Name}: Capabilities has {missing}, which the store type does not implement. Implement the capability interface or remove the flag.");
            }

            // V26.
            if (type.StoreTimeout < MinStoreTimeout || type.StoreTimeout > MaxStoreTimeout)
            {
                errors.Add($"{type.Name}: StoreTimeout is {type.StoreTimeout}. Use 1 second to 5 minutes.");
            }

            CheckFields(type, errors);
        }

        // V17, extended. A user type that breaks the ID rule already has its V17 error.
        foreach (var tab in tabs ?? [])
        {
            if (tab.Tab.UserType is { } key && IdPattern().IsMatch(key) && !keys.Contains(key))
            {
                errors.Add($"{tab.Module.Name}: the user tab {tab.Tab.Component.FullName} has the user type '{key}', which is not registered. Register it with AddUserStore, or use null for every user type.");
            }
        }

        foreach (var action in actions ?? [])
        {
            if (action.Action.UserType is { } key && IdPattern().IsMatch(key) && !keys.Contains(key))
            {
                errors.Add($"{action.Module.Name}: the action '{action.Action.Id}' has the user type '{key}', which is not registered. Register it with AddUserStore, or use null for every user type.");
            }
        }

        return new AdminUserTypeCatalog(types, errors);
    }

    // V24, V25.
    private static void CheckFields(AdminUserType type, List<string> errors)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in type.Fields)
        {
            if (field is null)
            {
                errors.Add($"{type.Name}: Fields has a null entry.");
                continue;
            }

            var name = $"{type.Name}: the field '{field.Key}'";
            if (field.Key is null || field.Key.Length > MaxFieldKeyLength || !IdPattern().IsMatch(field.Key))
            {
                errors.Add($"{name}: the key is not valid. Use ^[a-z][a-z0-9_]*$, at most {MaxFieldKeyLength} characters.");
            }
            else if (ReservedFieldKeys.Contains(field.Key))
            {
                errors.Add($"{name}: the key is reserved for a built-in value ({string.Join(", ", ReservedFieldKeys.Order(StringComparer.Ordinal))}).");
            }
            else if (!keys.Add(field.Key))
            {
                errors.Add($"{name}: the key is used twice.");
            }

            if (string.IsNullOrWhiteSpace(field.Label))
            {
                errors.Add($"{name}: Label is empty.");
            }

            if (!Enum.IsDefined(field.Kind))
            {
                errors.Add($"{name}: Kind {(int)field.Kind} is not a field kind.");
                continue;
            }

            if (field.Filterable && field.Kind is not (AdminUserFieldKind.Text or AdminUserFieldKind.Boolean or AdminUserFieldKind.Choice))
            {
                errors.Add($"{name}: Filterable is only for the kinds Text, Boolean and Choice, not {field.Kind}.");
            }

            CheckChoices(field, name, errors);
            CheckText(field, name, errors);
            CheckLimits(field, name, errors);
        }
    }

    private static void CheckChoices(AdminUserField field, string name, List<string> errors)
    {
        var choices = field.Choices ?? [];
        if (field.Kind != AdminUserFieldKind.Choice)
        {
            if (choices.Count > 0)
            {
                errors.Add($"{name}: Choices is only for the kind Choice.");
            }

            return;
        }

        if (choices.Count == 0)
        {
            errors.Add($"{name}: a Choice field needs at least one choice.");
            return;
        }

        if (choices.Any(c => c is null || string.IsNullOrEmpty(c.Value) || string.IsNullOrWhiteSpace(c.Label)))
        {
            errors.Add($"{name}: every choice needs a value and a label.");
        }
        else if (choices.Select(c => c.Value).Distinct(StringComparer.Ordinal).Count() != choices.Count)
        {
            errors.Add($"{name}: the choice values are not unique.");
        }
    }

    private static void CheckText(AdminUserField field, string name, List<string> errors)
    {
        var isText = IsTextKind(field.Kind);
        if (field.MaxLength is { } maxLength && (!isText || maxLength is < 1 or > MaxMaxLength))
        {
            errors.Add($"{name}: MaxLength is {maxLength}. Use 1 to {MaxMaxLength}, on a text kind only.");
        }

        if (field.Pattern is null)
        {
            return;
        }

        if (!isText)
        {
            errors.Add($"{name}: Pattern is only for the text kinds.");
            return;
        }

        try
        {
            _ = new Regex(field.Pattern, RegexOptions.CultureInvariant, PatternTimeout);
        }
        catch (ArgumentException ex)
        {
            errors.Add($"{name}: Pattern does not compile: {ex.Message}");
        }
    }

    private static void CheckLimits(AdminUserField field, string name, List<string> errors)
    {
        if (field.Min is null && field.Max is null)
        {
            return;
        }

        var valueType = field.Kind switch
        {
            AdminUserFieldKind.WholeNumber => typeof(long),
            AdminUserFieldKind.DecimalNumber => typeof(decimal),
            AdminUserFieldKind.Date => typeof(DateOnly),
            AdminUserFieldKind.DateTime => typeof(DateTimeOffset),
            _ => null,
        };
        if (valueType is null)
        {
            errors.Add($"{name}: Min and Max are only for the kinds WholeNumber, DecimalNumber, Date and DateTime.");
            return;
        }

        var ok = true;
        foreach (var (limit, value) in new[] { ("Min", field.Min), ("Max", field.Max) })
        {
            if (value is not null && value.GetType() != valueType)
            {
                errors.Add($"{name}: {limit} is a {value.GetType().Name}; the kind {field.Kind} needs a {valueType.Name}.");
                ok = false;
            }
        }

        if (ok && field.Min is IComparable min && field.Max is not null && min.CompareTo(field.Max) > 0)
        {
            errors.Add($"{name}: Min is greater than Max.");
        }
    }

    public static bool IsTextKind(AdminUserFieldKind kind) =>
        kind is AdminUserFieldKind.Text or AdminUserFieldKind.MultilineText or AdminUserFieldKind.Phone or AdminUserFieldKind.Url;

    [GeneratedRegex("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
