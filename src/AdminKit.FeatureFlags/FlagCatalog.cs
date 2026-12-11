using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.FeatureFlags;

/// <summary>The public read-only view of <see cref="FlagsSettings"/>.</summary>
internal sealed class FlagCatalog : IAdminFeatureFlagCatalog
{
    private readonly FlagsSettings _settings;

    public FlagCatalog(FlagsSettings settings)
    {
        _settings = settings;
        Flags = [.. settings.Declarations.Select(d => new AdminFeatureFlagInfo(
            d.Key, ToPublic(d.Type), d.Public, d.Description, d.Group, d.Default))];
        LiveOptionsTypes = [.. settings.LiveOptions.Select(b => b.OptionsType)];
        DynamicKeys = settings.Dynamic is { } dynamic ? new AdminFeatureFlagDynamicKeysInfo(dynamic.Prefix, dynamic.MaxKeys, dynamic.MaxTotalBytes) : null;
    }

    public IReadOnlyList<AdminFeatureFlagInfo> Flags { get; }

    public IReadOnlyList<Type> LiveOptionsTypes { get; }

    public AdminFeatureFlagDynamicKeysInfo? DynamicKeys { get; }

    public AdminFeatureFlagInfo? Find(string key) =>
        _settings.Find(key) is { } declaration ? Flags.First(f => string.Equals(f.Key, declaration.Key, StringComparison.OrdinalIgnoreCase)) : null;

    private static AdminFeatureFlagValueType ToPublic(FlagValueType type) => type switch
    {
        FlagValueType.Bool => AdminFeatureFlagValueType.Bool,
        FlagValueType.String => AdminFeatureFlagValueType.Text,
        FlagValueType.Integer => AdminFeatureFlagValueType.WholeNumber,
        FlagValueType.Number => AdminFeatureFlagValueType.DecimalNumber,
        FlagValueType.Json => AdminFeatureFlagValueType.Json,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}

/// <summary>
/// The public evaluator of the checks on a proposed change. It runs <see cref="FlagChecks"/>, the code of the
/// admin page, on the state without overrides and the state after the change.
/// </summary>
internal sealed class FlagRuleEvaluator(
    FlagsSettings settings,
    FlagsConfigurationProvider provider,
    FlagRuleRunner rules,
    IServiceScopeFactory scopes) : IAdminFeatureFlagRuleEvaluator
{
    public async Task<AdminFeatureFlagEvaluation> EvaluateAsync(string key, string? value, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(configuration);
        var declaration = settings.Find(key);
        if (declaration is null && !(settings.Dynamic?.IsUnder(key) ?? false))
        {
            throw new ArgumentException($"\"{key}\" is not a declared key.", nameof(key));
        }

        var canonicalKey = declaration?.Key ?? key;
        if (declaration is not null && value is not null && !FlagValues.TryParse(declaration, value, out value!, out var error))
        {
            return new AdminFeatureFlagEvaluation([error ?? "The value is not valid."], []);
        }

        var flagsConfiguration = new FlagsConfiguration(configuration, provider);
        var before = new FlagsState(settings, new Dictionary<string, string>(), flagsConfiguration.Lower);
        var after = before.With(canonicalKey, value);
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var checks = new FlagChecks(settings, flagsConfiguration, rules, scope.ServiceProvider);
            var outcome = await checks.RunAsync(before, after, canonicalKey, isReset: value is null, confirmWarnings: true, cancellationToken).ConfigureAwait(false);
            return outcome.Stop is { } stop
                ? new AdminFeatureFlagEvaluation(stop.Messages, [])
                : new AdminFeatureFlagEvaluation([], outcome.Warnings);
        }
    }
}
