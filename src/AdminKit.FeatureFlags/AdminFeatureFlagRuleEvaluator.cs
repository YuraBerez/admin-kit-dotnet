using Microsoft.Extensions.Configuration;

namespace AdminKit;

/// <summary>The errors and warnings that the checks report for a proposed change.</summary>
public sealed class AdminFeatureFlagEvaluation
{
    internal AdminFeatureFlagEvaluation(IReadOnlyList<string> errors, IReadOnlyList<string> warnings)
    {
        Errors = errors;
        Warnings = warnings;
    }

    /// <summary>
    /// The errors that the change introduces. The admin page refuses a change with such an error. An
    /// error that the state already has before the change is not in the list.
    /// </summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>The warnings of the state after the change. The admin must confirm a change with a warning.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>True when the admin page accepts the change: <see cref="Errors"/> is empty.</summary>
    public bool IsAllowed => Errors.Count == 0;
}

/// <summary>
/// Checks a proposed change as the admin page does, without a database and without a write: first the
/// validators of the live options types that the key touches, then the rules (<c>Requires</c>,
/// <c>RequiresConfiguration</c> and every <see cref="IAdminFeatureFlagRule"/>). Use it to test the rules
/// of a host. A host must not implement this interface: members may be added in a minor version.
/// </summary>
public interface IAdminFeatureFlagRuleEvaluator
{
    /// <summary>Checks the state after a change.</summary>
    /// <param name="key">A declared key, or a key under the prefix of the dynamic keys.</param>
    /// <param name="value">The new value as text, or null to remove the override.</param>
    /// <param name="configuration">
    /// The configuration of the host (use the <c>IConfigurationRoot</c> of the host or of a test). Its
    /// values below the flags source give the value of every key that has no override. No other override
    /// is set. A key that the configuration does not set uses the code default.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the check.</param>
    /// <returns>
    /// The errors that the change introduces and the warnings of the new state, as the admin page shows
    /// them. A value that is not valid for the type is an error.
    /// </returns>
    /// <exception cref="ArgumentException">The key is not declared and is not a dynamic key.</exception>
    Task<AdminFeatureFlagEvaluation> EvaluateAsync(string key, string? value, IConfiguration configuration, CancellationToken cancellationToken = default);
}
