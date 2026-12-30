using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.FeatureFlags;

/// <summary>The result of <see cref="FlagChecks"/>: a result that stops the change, or the warnings that the audit lists.</summary>
/// <param name="Stop">The result that ends the change, or null when the change can go on.</param>
/// <param name="Warnings">The warnings of the new state; the audit lists them when the admin confirmed.</param>
internal sealed record FlagCheckOutcome(FlagChangeResult? Stop, string[] Warnings);

/// <summary>
/// The checks that a change of a key passes before the write (plan 4.5 and 6), the same for a set, a
/// reset, a create and a delete: the validators of the live options types that the key touches, then the
/// rules on the state after the change. A new error refuses the change; an error that the current
/// state already has does not; a warning needs the confirmation.
/// </summary>
internal sealed class FlagChecks(FlagsSettings settings, FlagsConfiguration configuration, FlagRuleRunner rules, IServiceProvider services)
{
    public async Task<FlagCheckOutcome> RunAsync(
        FlagsState before,
        FlagsState after,
        string key,
        bool isReset,
        bool confirmWarnings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (ValidateOptions(key, before, after) is { Count: > 0 } failures)
        {
            return new FlagCheckOutcome(new FlagChangeResult(FlagChangeStatus.Invalid, failures) { Code = FlagChangeCodes.OptionsInvalid }, []);
        }

        var change = new AdminFeatureFlagChange(key, after.Effective(key), isReset);
        var afterIssues = await rules.RunAsync(after, change, configuration.Configuration, cancellationToken).ConfigureAwait(false);
        if (afterIssues.Any(i => i.IsError))
        {
            var beforeErrors = (await rules.RunAsync(before, null, configuration.Configuration, cancellationToken).ConfigureAwait(false))
                .Where(i => i.IsError).Select(i => (i.Key, i.Message)).ToHashSet();
            var newErrors = afterIssues.Where(i => i.IsError && !beforeErrors.Contains((i.Key, i.Message))).Select(i => i.Message).Distinct().ToArray();
            if (newErrors.Length > 0)
            {
                return new FlagCheckOutcome(FlagChangeResult.Coded(FlagChangeStatus.Refused, FlagChangeCodes.RuleError, newErrors), []);
            }
        }

        var warnings = afterIssues.Where(i => !i.IsError).Select(i => i.Message).Distinct().ToArray();
        return warnings.Length > 0 && !confirmWarnings
            ? new FlagCheckOutcome(FlagChangeResult.Coded(FlagChangeStatus.NeedsConfirmation, FlagChangeCodes.RuleWarning, warnings) with { WarningCount = warnings.Length }, warnings)
            : new FlagCheckOutcome(null, warnings);
    }

    // Plan 4.5: bind the section of each live options type that the key touches from a candidate
    // configuration (the host configuration, then the keys as they are after the change) and run the
    // validators of the type.
    private List<string> ValidateOptions(string key, FlagsState before, FlagsState after)
    {
        var failures = new List<string>();
        var bindings = settings.LiveOptions.Where(b => b.Covers(key)).ToList();
        if (bindings.Count == 0)
        {
            return failures;
        }

        // A key that the change removes (a deleted dynamic key) is set to null, so the value that the
        // flags source still holds does not show through.
        var values = after.ConfigurationValues();
        foreach (var removed in before.ConfigurationValues().Keys)
        {
            values.TryAdd(removed, null);
        }

        var candidate = new ConfigurationBuilder()
            .AddConfiguration(configuration.Configuration, shouldDisposeConfiguration: false)
            .AddInMemoryCollection(values)
            .Build();
        try
        {
            foreach (var binding in bindings)
            {
                failures.AddRange(binding.Validate(services, candidate));
            }
        }
        finally
        {
            (candidate as IDisposable)?.Dispose();
        }

        return failures;
    }
}
