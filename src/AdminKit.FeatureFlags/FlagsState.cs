namespace AdminKit.FeatureFlags;

/// <summary>Where the value of a key comes from (plan 4.1).</summary>
internal enum FlagSource
{
    Override,
    Configuration,
    CodeDefault,
    NotSet,
}

/// <summary>
/// The values of the declared keys: the valid overrides, then the configuration below the flags source,
/// then the code default (plan 4.1). Immutable; <see cref="With"/> gives the state after a change.
/// </summary>
internal sealed class FlagsState
{
    private readonly FlagsSettings _settings;
    private readonly IReadOnlyDictionary<string, string> _overrides;
    private readonly Func<string, string?> _lower;

    public FlagsState(FlagsSettings settings, IReadOnlyDictionary<string, string> overrides, Func<string, string?> lower)
    {
        _settings = settings;
        _overrides = overrides;
        _lower = lower;
    }

    /// <summary>The valid overrides by canonical key.</summary>
    public IReadOnlyDictionary<string, string> Overrides => _overrides;

    /// <summary>
    /// The value of a declared key, or of a dynamic key (an override with no lower value and no code
    /// default), or null (not known, or no value).
    /// </summary>
    public string? Effective(string key) =>
        _settings.Find(key) is { } declaration
            ? Override(declaration.Key) ?? Lower(declaration.Key) ?? declaration.Default
            : Override(key);

    public FlagSource SourceOf(string key)
    {
        if (_settings.Find(key) is not { } declaration)
        {
            return Override(key) is not null ? FlagSource.Override : FlagSource.NotSet;
        }

        return Override(declaration.Key) is not null ? FlagSource.Override
            : Lower(declaration.Key) is not null ? FlagSource.Configuration
            : declaration.Default is not null ? FlagSource.CodeDefault
            : FlagSource.NotSet;
    }

    /// <summary>The configuration value of a declared key (below the flags source), or null.</summary>
    public string? Lower(string key) => _lower(key);

    /// <summary>The override of a declared key, or null.</summary>
    public string? Override(string key) => _overrides.TryGetValue(key, out var value) ? value : null;

    /// <summary>The state with a new override (or without it, for a null value).</summary>
    public FlagsState With(string key, string? value)
    {
        var overrides = new Dictionary<string, string>(_overrides, StringComparer.OrdinalIgnoreCase);
        if (value is null)
        {
            overrides.Remove(key);
        }
        else
        {
            overrides[key] = value;
        }

        return new FlagsState(_settings, overrides, _lower);
    }

    /// <summary>
    /// The values that the configuration shows for the declared keys and the dynamic keys in this state: the
    /// override, else the lower value, else null (no value). The code default is not in the configuration (Q14).
    /// </summary>
    public Dictionary<string, string?> ConfigurationValues()
    {
        var values = _settings.Declarations.ToDictionary(d => d.Key, d => Override(d.Key) ?? Lower(d.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in _overrides)
        {
            values.TryAdd(key, value);
        }

        return values;
    }
}
