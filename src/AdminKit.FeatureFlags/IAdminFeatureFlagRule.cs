using AdminKit.FeatureFlags;
using Microsoft.Extensions.Configuration;

namespace AdminKit;

/// <summary>
/// A rule of the host that checks the feature flags before a change is saved, and the current state
/// for the admin page. An error refuses a change; a warning needs a confirmation of the admin.
/// </summary>
public interface IAdminFeatureFlagRule
{
    /// <summary>Checks the state of <paramref name="context"/> and reports errors and warnings on it.</summary>
    /// <param name="context">The values to check and the methods that report a problem.</param>
    /// <param name="cancellationToken">Cancelled after 5 seconds.</param>
    /// <returns>A task that completes when the check is done.</returns>
    ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken);
}

/// <summary>The change that a rule checks.</summary>
public sealed class AdminFeatureFlagChange
{
    internal AdminFeatureFlagChange(string key, string? value, bool isReset)
    {
        Key = key;
        Value = value;
        IsReset = isReset;
    }

    /// <summary>The declared key that changes.</summary>
    public string Key { get; }

    /// <summary>The value of the key after the change, or null when it has no value then.</summary>
    public string? Value { get; }

    /// <summary>True when the change removes the override (the configuration value applies again).</summary>
    public bool IsReset { get; }
}

/// <summary>
/// The state that a rule checks: the values after the change (fresh from the database), and the
/// methods that report an error or a warning. Never put a configuration value into a message.
/// </summary>
public sealed class AdminFeatureFlagRuleContext
{
    private readonly FlagsState _state;
    private readonly List<FlagIssue> _issues = [];

    internal AdminFeatureFlagRuleContext(FlagsState state, AdminFeatureFlagChange? change, IConfiguration configuration)
    {
        _state = state;
        Change = change;
        Configuration = configuration;
    }

    /// <summary>The change, or null when the admin page checks the current state.</summary>
    public AdminFeatureFlagChange? Change { get; }

    /// <summary>The configuration of the process, for a check that a value exists.</summary>
    public IConfiguration Configuration { get; }

    internal IReadOnlyList<FlagIssue> Issues => _issues;

    /// <summary>The value of a declared key in the checked state, or null (not declared, or no value).</summary>
    /// <param name="key">A declared key.</param>
    /// <returns>The value as text.</returns>
    public string? GetValue(string key) => _state.Effective(key);

    /// <summary>True when the declared bool flag is on in the checked state; false when it is off or has no value.</summary>
    /// <param name="key">A declared bool flag.</param>
    /// <returns>The flag value.</returns>
    public bool IsOn(string key) => bool.TryParse(GetValue(key), out var on) && on;

    /// <summary>Reports an error: a change that makes this error is refused.</summary>
    /// <param name="key">The key that the message is about.</param>
    /// <param name="message">A text for the admin.</param>
    public void Error(string key, string message) => _issues.Add(new FlagIssue(key, message, IsError: true));

    /// <summary>Reports a warning: the admin must confirm a change that makes it.</summary>
    /// <param name="key">The key that the message is about.</param>
    /// <param name="message">A text for the admin.</param>
    public void Warning(string key, string message) => _issues.Add(new FlagIssue(key, message, IsError: false));
}
