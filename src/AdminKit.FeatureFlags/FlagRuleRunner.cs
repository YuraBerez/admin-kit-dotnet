using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.FeatureFlags;

/// <summary>
/// Runs the built-in and the host rules on a state (plan 6). Each host rule is made in a new scope and
/// has 5 seconds. A rule that throws or times out gives an error (fail closed) and a log line with the
/// rule type and the exception type.
/// </summary>
internal sealed partial class FlagRuleRunner(
    FlagsSettings settings,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<FlagRuleRunner> logger)
{
    /// <summary>The text of a rule that failed.</summary>
    public const string RuleFailed = "A rule check failed.";

    public async Task<IReadOnlyList<FlagIssue>> RunAsync(
        FlagsState state,
        AdminFeatureFlagChange? change,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var issues = new List<FlagIssue>();
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var rules = settings.Rules.Select(r => (Rule: (IAdminFeatureFlagRule?)r, Type: r.GetType()))
                .Concat(settings.RuleTypes.Select(t => (Rule: (IAdminFeatureFlagRule?)null, Type: t)));
            foreach (var (instance, type) in rules)
            {
                var context = new AdminFeatureFlagRuleContext(state, change, configuration);
                try
                {
                    var rule = instance ?? (IAdminFeatureFlagRule)scope.ServiceProvider.GetRequiredService(type);
                    using var timeout = new CancellationTokenSource(FlagsSettings.RuleTimeout, time);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                    await rule.CheckAsync(context, linked.Token).AsTask().WaitAsync(linked.Token).ConfigureAwait(false);
                    issues.AddRange(context.Issues);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not OutOfMemoryException)
                {
                    LogRuleFailed(logger, type.FullName ?? type.Name, ex.GetType().Name);
                    issues.Add(new FlagIssue(change?.Key ?? string.Empty, RuleFailed, IsError: true));
                }
            }
        }

        return issues;
    }

    [LoggerMessage(EventId = 30, Level = LogLevel.Error, Message = "AdminKit feature flags: the rule {Rule} failed ({Exception}). The change is refused.")]
    private static partial void LogRuleFailed(ILogger logger, string rule, string exception);
}
