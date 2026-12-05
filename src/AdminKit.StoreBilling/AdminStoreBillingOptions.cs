using System.Text.RegularExpressions;
using AdminKit.StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit;

/// <summary>
/// The options of the billing module (<see cref="AdminKitBuilderStoreBillingExtensions.AddStoreBilling"/>).
/// Every method checks its arguments at the call.
/// </summary>
public sealed partial class AdminStoreBillingOptions
{
    private const int MaxUserTypeLength = 40;
    private const int MaxSubjectTypeLength = 64;

    /// <summary>The most user types that one module maps (each needs its own tab component type).</summary>
    internal const int MaxUserTypes = 8;
    private static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, string> _subjectTypes = new(StringComparer.Ordinal);
    private readonly List<string> _userTypes = [];
    private TimeSpan _operationTimeout = TimeSpan.FromSeconds(30);
    private Type? _deadLetterStore;

    internal AdminStoreBillingOptions()
    {
    }

    /// <summary>
    /// Timeout of one StoreBilling call: 1 second to 5 minutes. The default is 30 seconds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1 second or more than 5 minutes.</exception>
    public TimeSpan OperationTimeout
    {
        get => _operationTimeout;
        set
        {
            if (value < MinTimeout || value > MaxTimeout)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "OperationTimeout must be 1 second to 5 minutes.");
            }

            _operationTimeout = value;
        }
    }

    /// <summary>
    /// Maps an AdminKit user type to the StoreBilling subject type of these users. The subject ID
    /// is the AdminKit user ID, unchanged. Two user types cannot share one subject type. The user
    /// detail page of a mapped type gets the "Subscriptions" tab; the user type must be registered
    /// (<c>AddUserStore</c>), or the host start fails. At most 8 user types are mapped.
    /// </summary>
    /// <param name="userType">The AdminKit user type key (<c>^[a-z][a-z0-9_]*$</c>, 1 to 40 characters). A key is mapped once.</param>
    /// <param name="subjectType">The <see cref="EntitlementSubject.Type"/> of these users: not empty, at most 64 characters, no leading or trailing space. The default is <see cref="EntitlementSubject.DefaultType"/>.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">An argument breaks a rule, the user type is already mapped, another user type uses the subject type, or 8 user types are already mapped.</exception>
    public AdminStoreBillingOptions MapUserType(string userType, string subjectType = EntitlementSubject.DefaultType)
    {
        ArgumentNullException.ThrowIfNull(userType);
        ArgumentNullException.ThrowIfNull(subjectType);
        if (userType.Length > MaxUserTypeLength || !UserTypePattern().IsMatch(userType))
        {
            throw new ArgumentException($"The user type key '{userType}' must match ^[a-z][a-z0-9_]*$ and have 1 to {MaxUserTypeLength} characters.", nameof(userType));
        }

        if (string.IsNullOrWhiteSpace(subjectType) || subjectType.Length > MaxSubjectTypeLength || subjectType.Trim().Length != subjectType.Length)
        {
            throw new ArgumentException($"The subject type of '{userType}' must not be empty, must have at most {MaxSubjectTypeLength} characters and no leading or trailing space.", nameof(subjectType));
        }

        if (_subjectTypes.ContainsKey(userType))
        {
            throw new ArgumentException($"The user type '{userType}' is already mapped.", nameof(userType));
        }

        // B3: one subject space would show the grants of one user type on the tab of another.
        foreach (var (other, type) in _subjectTypes)
        {
            if (string.Equals(type, subjectType, StringComparison.Ordinal))
            {
                throw new ArgumentException($"The user type '{other}' already uses the subject type '{subjectType}'. Two user types cannot share one subject type.", nameof(subjectType));
            }
        }

        if (_userTypes.Count == MaxUserTypes)
        {
            throw new ArgumentException($"At most {MaxUserTypes} user types can be mapped.", nameof(userType));
        }

        _subjectTypes.Add(userType, subjectType);
        _userTypes.Add(userType);
        return this;
    }

    /// <summary>
    /// Registers the host's dead-letter store (scoped) and adds the "Dead letters" page to the
    /// Billing menu. The page only reads the store (<c>billing.read</c>). Without this call the
    /// menu has no dead-letter item, and the page says that dead letters are not set up.
    /// </summary>
    /// <typeparam name="TStore">The host's implementation over its notification inbox.</typeparam>
    /// <returns>These options.</returns>
    /// <exception cref="InvalidOperationException">A dead-letter store is already set.</exception>
    public AdminStoreBillingOptions UseDeadLetters<TStore>()
        where TStore : class, IAdminBillingDeadLetterStore
    {
        if (_deadLetterStore is not null)
        {
            throw new InvalidOperationException($"The dead-letter store is already set to {_deadLetterStore.Name}.");
        }

        _deadLetterStore = typeof(TStore);
        return this;
    }

    /// <summary>A snapshot of the options for the services.</summary>
    internal BillingSettings Build() => new(new Dictionary<string, string>(_subjectTypes, StringComparer.Ordinal), _operationTimeout, [.. _userTypes], _deadLetterStore);

    [GeneratedRegex("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex UserTypePattern();
}
