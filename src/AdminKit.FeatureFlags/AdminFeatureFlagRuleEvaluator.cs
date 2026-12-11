using Microsoft.Extensions.Configuration;

namespace AdminKit;

/// <summary>The errors and warnings that the rules report for a proposed change.</summary>
public sealed class AdminFeatureFlagEvaluation
{
    internal AdminFeatureFlagEvaluation(IReadOnlyList<string> errors, IReadOnlyList<string> warnings)
    {
        Errors = errors;
        Warnings = warnings;
    }

    /// <summary>The errors. A change with an error is refused.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>The warnings. The admin must confirm a change with a warning.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>True when there is no error.</summary>
    public bool IsAllowed => Errors.Count == 0;
}

/// <summary>
/// Runs the rules of the host (<c>Requires</c>, <c>RequiresConfiguration</c> and every
/// <see cref="IAdminFeatureFlagRule"/>) on a proposed change, without a database and without a write.
/// Use it to test the rules of a host.
/// </summary>
public interface IAdminFeatureFlagRuleEvaluator
{
    /// <summary>Runs the rules on the state after a change.</summary>
    /// <param name="key">A declared key, or a key under the prefix of the dynamic keys.</param>
    /// <param name="value">The new value as text, or null to remove the override.</param>
    /// <param name="configuration">
    /// The configuration that gives the values of every other key and is shown to the rules. A key that
    /// the configuration does not set uses the code default.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the check.</param>
    /// <returns>The errors and warnings of the rules. A value that is not valid for the type is an error.</returns>
    /// <exception cref="ArgumentException">The key is not declared and is not a dynamic key.</exception>
    Task<AdminFeatureFlagEvaluation> EvaluateAsync(string key, string? value, IConfiguration configuration, CancellationToken cancellationToken = default);
}
