using Microsoft.Extensions.Options;

namespace AdminKit.FeatureFlags;

/// <summary><c>Requires(key, requiredFlag)</c>: <c>key</c> on needs <c>requiredFlag</c> on.</summary>
internal sealed class RequiresRule(string key, string requiredFlag) : IAdminFeatureFlagRule, IFlagRuleKeys
{
    public string Name => $"Requires(\"{key}\", \"{requiredFlag}\")";

    public IEnumerable<(string Key, bool MustBeBool)> Keys => [(key, true), (requiredFlag, true)];

    public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsOn(key) && !context.IsOn(requiredFlag))
        {
            context.Error(key, $"{key} needs {requiredFlag} to be on.");
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary><c>RequiresConfiguration(key, keys)</c>: <c>key</c> on needs a value at each configuration key.</summary>
internal sealed class RequiresConfigurationRule(string key, string[] configurationKeys) : IAdminFeatureFlagRule, IFlagRuleKeys
{
    public string Name => $"RequiresConfiguration(\"{key}\")";

    public IEnumerable<(string Key, bool MustBeBool)> Keys => [(key, true)];

    public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.IsOn(key))
        {
            return ValueTask.CompletedTask;
        }

        foreach (var required in configurationKeys)
        {
            // A declared key is read from the checked state; another key from the configuration. The
            // message names the key only, never the value.
            var value = context.GetValue(required) ?? context.Configuration[required];
            if (string.IsNullOrEmpty(value))
            {
                context.Error(key, $"{key} needs the configuration value {required}.");
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// <see cref="IOptions{TOptions}"/> over <see cref="IOptionsMonitor{TOptions}.CurrentValue"/>, so a
/// consumer of <c>IOptions&lt;T&gt;</c> sees an override (plan 4.5). The consumer must read
/// <see cref="Value"/> at each use and must not keep the object.
/// </summary>
internal sealed class LiveOptions<TOptions>(IOptionsMonitor<TOptions> monitor) : IOptions<TOptions>
    where TOptions : class
{
    public TOptions Value => monitor.CurrentValue;
}
