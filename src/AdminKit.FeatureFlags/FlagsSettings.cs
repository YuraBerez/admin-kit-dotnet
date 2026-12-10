namespace AdminKit.FeatureFlags;

/// <summary>
/// The checked declarations, rules and options of <see cref="AdminFeatureFlagsBuilder"/>. The problems
/// that need no configuration are found here; <see cref="FlagsStartCheck"/> reports them on start with
/// the problems of the configuration, in one exception.
/// </summary>
internal sealed class FlagsSettings
{
    public const int MaxKeys = 500;

    public static readonly TimeSpan MinReloadInterval = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan MaxReloadInterval = TimeSpan.FromMinutes(10);

    /// <summary>The time of one rule check.</summary>
    public static readonly TimeSpan RuleTimeout = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, FlagDeclaration> _byKey;

    private FlagsSettings(IReadOnlyList<FlagDeclaration> declarations, IReadOnlyList<string> problems)
    {
        Declarations = declarations;
        Problems = problems;
        _byKey = new Dictionary<string, FlagDeclaration>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in declarations)
        {
            _byKey.TryAdd(declaration.Key, declaration);
        }
    }

    /// <summary>The valid declarations in the order of the builder.</summary>
    public IReadOnlyList<FlagDeclaration> Declarations { get; }

    /// <summary>The problems that the builder has without the configuration.</summary>
    public IReadOnlyList<string> Problems { get; }

    public TimeSpan ReloadInterval { get; private init; }

    public bool RequireInitialLoad { get; private init; }

    public AdminFeatureFlagLaterSources LaterSources { get; private init; }

    /// <summary>The resources type of <c>UseStrings</c>, or null: descriptions and groups show as they are.</summary>
    public Type? StringsType { get; private init; }

    /// <summary>The settings of the dynamic keys, or null when they are not on (plan 3.4).</summary>
    public DynamicKeySettings? Dynamic { get; private init; }

    /// <summary>True for <c>AddAdminKitFeatureFlagReader</c>: no module, no writes.</summary>
    public bool ReaderMode { get; private init; }

    public IReadOnlyList<IAdminFeatureFlagRule> Rules { get; private init; } = [];

    public IReadOnlyList<Type> RuleTypes { get; private init; } = [];

    public IReadOnlyList<LiveOptionsBinding> LiveOptions { get; private init; } = [];

    /// <summary>The time for one read of the overrides: pool wait, connection open and query (plan 4.3).</summary>
    public TimeSpan ReadBudget { get; internal set; } = TimeSpan.FromSeconds(5);

    /// <summary>The declaration of a key (case-insensitive), or null.</summary>
    public FlagDeclaration? Find(string key) => key is not null && _byKey.TryGetValue(key, out var declaration) ? declaration : null;

    internal static FlagsSettings Create(
        AdminFeatureFlagsBuilder builder,
        bool readerMode,
        IReadOnlyList<FlagDeclaration> declared,
        IReadOnlyList<IAdminFeatureFlagRule> rules,
        IReadOnlyList<Type> ruleTypes,
        IReadOnlyList<LiveOptionsBinding> liveOptions,
        IReadOnlyList<string> builderProblems)
    {
        var problems = new List<string>(builderProblems);
        var valid = new List<FlagDeclaration>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in declared)
        {
            if (!FlagKeys.IsValidKey(declaration.Key))
            {
                problems.Add($"\"{declaration.Key}\" is not a valid key: use 1 to {FlagKeys.MaxSegments} segments of letters, digits and _ (each starts with a letter), joined by ':', at most {FlagKeys.MaxLength} characters.");
            }
            else if (FlagKeys.SecretWord(declaration.Key) is { } word)
            {
                problems.Add($"\"{declaration.Key}\" looks like a secret (\"{word}\"). Never declare a secret as a feature flag.");
            }
            else if (!seen.Add(declaration.Key))
            {
                problems.Add($"\"{declaration.Key}\" is declared twice (keys are not case-sensitive).");
            }
            else
            {
                valid.Add(declaration);
                problems.AddRange(declaration.Limits.Problems(declaration.Type).Select(p => $"\"{declaration.Key}\": {p}"));
                if (declaration.Default is not null && !FlagValues.TryParse(declaration, declaration.Default, out _, out var defaultError))
                {
                    problems.Add($"\"{declaration.Key}\": the default is not valid. {defaultError}");
                }
            }
        }

        if (builder.DynamicKeys is { } dynamicKeys)
        {
            problems.AddRange(dynamicKeys.Problems(valid));
        }

        if (declared.Count > MaxKeys)
        {
            problems.Add($"{declared.Count} keys are declared; the limit is {MaxKeys}.");
        }

        if (builder.ReloadInterval < MinReloadInterval || builder.ReloadInterval > MaxReloadInterval)
        {
            problems.Add($"ReloadInterval must be {MinReloadInterval.TotalSeconds:0} seconds to {MaxReloadInterval.TotalMinutes:0} minutes.");
        }

        var settings = new FlagsSettings(valid, problems)
        {
            ReloadInterval = builder.ReloadInterval,
            RequireInitialLoad = builder.RequireInitialLoad,
            LaterSources = builder.LaterSources,
            ReaderMode = readerMode,
            StringsType = builder.StringsType,
            Dynamic = builder.DynamicKeys,
            Rules = rules,
            RuleTypes = ruleTypes,
            LiveOptions = liveOptions,
        };
        foreach (var rule in rules.OfType<IFlagRuleKeys>())
        {
            foreach (var (key, mustBeBool) in rule.Keys)
            {
                var declaration = settings.Find(key);
                if (declaration is null)
                {
                    problems.Add($"{rule.Name}: \"{key}\" is not a declared key.");
                }
                else if (mustBeBool && declaration.Type != FlagValueType.Bool)
                {
                    problems.Add($"{rule.Name}: \"{key}\" is not a bool flag.");
                }
            }
        }

        return settings;
    }
}

/// <summary>A built-in rule that names declared keys, so the start can check them.</summary>
internal interface IFlagRuleKeys
{
    string Name { get; }

    IEnumerable<(string Key, bool MustBeBool)> Keys { get; }
}

/// <summary>A type of <c>AddLiveOptions</c>, its section and the check of a candidate configuration.</summary>
internal sealed record LiveOptionsBinding(
    Type OptionsType,
    string SectionPath,
    Func<IServiceProvider, Microsoft.Extensions.Configuration.IConfiguration, IReadOnlyList<string>> Validate)
{
    /// <summary>True when a change of <paramref name="key"/> can change the options: the same path, a parent or a child.</summary>
    public bool Covers(string key) =>
        string.Equals(key, SectionPath, StringComparison.OrdinalIgnoreCase)
        || key.StartsWith(SectionPath + ":", StringComparison.OrdinalIgnoreCase)
        || SectionPath.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase);
}
