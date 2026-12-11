using Microsoft.Extensions.Configuration;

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
        FlagValueType.Number => AdminFeatureFlagValueType.Number,
        FlagValueType.Json => AdminFeatureFlagValueType.Json,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}

/// <summary>The public evaluator of the rules on a proposed change.</summary>
internal sealed class FlagRuleEvaluator(FlagsSettings settings, FlagRuleRunner rules) : IAdminFeatureFlagRuleEvaluator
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

        var state = new FlagsState(settings, new Dictionary<string, string>(), k => configuration[k]).With(canonicalKey, value);
        var change = new AdminFeatureFlagChange(canonicalKey, state.Effective(canonicalKey), isReset: value is null);
        var issues = await rules.RunAsync(state, change, configuration, cancellationToken).ConfigureAwait(false);
        return new AdminFeatureFlagEvaluation(
            [.. issues.Where(i => i.IsError).Select(i => i.Message).Distinct()],
            [.. issues.Where(i => !i.IsError).Select(i => i.Message).Distinct()]);
    }
}
