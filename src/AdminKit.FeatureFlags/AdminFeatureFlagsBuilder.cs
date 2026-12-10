using AdminKit.FeatureFlags;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AdminKit;

/// <summary>
/// Declares the feature flags that admins can change (the whitelist), their rules and the options
/// types that see a change (ADR-0014). Only a declared key can change. The same declarations must be
/// used in every process that reads the flags (the web host and each worker).
/// </summary>
public sealed class AdminFeatureFlagsBuilder
{
    private readonly List<FlagDeclaration> _declarations = [];
    private readonly List<IAdminFeatureFlagRule> _rules = [];
    private readonly List<Type> _ruleTypes = [];
    private readonly List<LiveOptionsBinding> _liveOptions = [];
    private readonly List<Action<IServiceCollection>> _services = [];
    private readonly List<string> _problems = [];

    internal AdminFeatureFlagsBuilder()
    {
    }

    /// <summary>
    /// The time between two reads of the overrides in each process. Default 30 seconds; 5 seconds to
    /// 10 minutes. A change applies in every process within this time plus 5 seconds.
    /// </summary>
    public TimeSpan ReloadInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When true, the start fails if the first read of the overrides fails. When false (default), the
    /// process starts with the configuration values and applies the overrides at the first good read.
    /// </summary>
    public bool RequireInitialLoad { get; set; }

    /// <summary>
    /// What happens on start when a configuration source after the flags source sets a declared key
    /// (an override of that key cannot win). Default <see cref="AdminFeatureFlagLaterSources.Fail"/>.
    /// </summary>
    public AdminFeatureFlagLaterSources LaterSources { get; set; }

    /// <summary>
    /// Makes the descriptions and groups of the declared keys keys of <c>IStringLocalizer&lt;TResources&gt;</c>.
    /// A text that is not a key of the resources shows as it is, so plain texts still work.
    /// </summary>
    /// <typeparam name="TResources">The marker type of the resources of the host.</typeparam>
    /// <returns>This builder.</returns>
    public AdminFeatureFlagsBuilder UseStrings<TResources>()
    {
        StringsType = typeof(TResources);
        return this;
    }

    internal Type? StringsType { get; private set; }

    /// <summary>Declares a bool flag that admins can turn on and off.</summary>
    /// <param name="key">The configuration key, for example <c>Checkout:NewFlow</c>.</param>
    /// <param name="configure">Sets the description, the group and the code default.</param>
    /// <returns>This builder.</returns>
    public AdminFeatureFlagsBuilder AddFlag(string key, Action<AdminFlagDefinition>? configure = null)
    {
        var definition = new AdminFlagDefinition();
        configure?.Invoke(definition);
        _declarations.Add(new FlagDeclaration(key ?? string.Empty, FlagValueType.Bool, definition.Description, definition.Group,
            definition.Default is { } value ? FlagValues.Format(value) : null));
        return this;
    }

    /// <summary>A rule: <paramref name="key"/> can be on only while <paramref name="requiredFlag"/> is on.</summary>
    /// <param name="key">A declared bool flag.</param>
    /// <param name="requiredFlag">A declared bool flag that <paramref name="key"/> needs.</param>
    /// <returns>This builder.</returns>
    public AdminFeatureFlagsBuilder Requires(string key, string requiredFlag)
    {
        _rules.Add(new RequiresRule(key ?? string.Empty, requiredFlag ?? string.Empty));
        return this;
    }

    /// <summary>
    /// A rule: <paramref name="key"/> can be on only while each configuration key has a value. The
    /// message names the configuration key, never its value.
    /// </summary>
    /// <param name="key">A declared bool flag.</param>
    /// <param name="configurationKeys">The configuration keys that must not be empty.</param>
    /// <returns>This builder.</returns>
    public AdminFeatureFlagsBuilder RequiresConfiguration(string key, params string[] configurationKeys)
    {
        _rules.Add(new RequiresConfigurationRule(key ?? string.Empty, configurationKeys ?? []));
        return this;
    }

    /// <summary>
    /// Adds a rule of the host. It is a scoped service, made in a new scope for each check, and has
    /// 5 seconds. A rule that throws or times out refuses the change.
    /// </summary>
    /// <typeparam name="TRule">The rule type.</typeparam>
    /// <returns>This builder.</returns>
    public AdminFeatureFlagsBuilder AddRule<TRule>()
        where TRule : class, IAdminFeatureFlagRule
    {
        if (!_ruleTypes.Contains(typeof(TRule)))
        {
            _ruleTypes.Add(typeof(TRule));
            _services.Add(s => s.TryAddScoped<TRule>());
        }

        return this;
    }

    /// <summary>
    /// Makes <see cref="IOptions{TOptions}"/> give the current value of
    /// <see cref="IOptionsMonitor{TOptions}"/>, so a consumer that injects <c>IOptions&lt;T&gt;</c> sees a
    /// change with no restart. The consumer must read <c>Value</c> at each use. Before a change of a key
    /// in <paramref name="sectionPath"/> is saved, the section is bound to a new
    /// <typeparamref name="TOptions"/> with the new value and every <see cref="IValidateOptions{TOptions}"/>
    /// runs for the default name; a failure refuses the change. <c>Configure</c> and
    /// <c>PostConfigure</c> delegates and named options are not part of that check.
    /// </summary>
    /// <typeparam name="TOptions">The options type that the host binds to <paramref name="sectionPath"/>.</typeparam>
    /// <param name="sectionPath">The configuration section of the options, for example <c>Checkout</c>.</param>
    /// <returns>This builder.</returns>
    public AdminFeatureFlagsBuilder AddLiveOptions<TOptions>(string sectionPath)
        where TOptions : class
    {
        if (string.IsNullOrEmpty(sectionPath) || !FlagKeys.IsValidKey(sectionPath))
        {
            _problems.Add($"AddLiveOptions<{typeof(TOptions).Name}>: \"{sectionPath}\" is not a valid configuration section path.");
            return this;
        }

        _liveOptions.Add(new LiveOptionsBinding(typeof(TOptions), sectionPath, (services, configuration) =>
        {
            var options = Activator.CreateInstance<TOptions>();
            configuration.GetSection(sectionPath).Bind(options);
            var failures = new List<string>();
            foreach (var validator in services.GetServices<IValidateOptions<TOptions>>())
            {
                var result = validator.Validate(Options.DefaultName, options);
                if (result.Failed)
                {
                    failures.AddRange(result.Failures ?? [result.FailureMessage]);
                }
            }

            return failures;
        }));
        _services.Add(s => s.AddSingleton<IOptions<TOptions>>(sp => new LiveOptions<TOptions>(sp.GetRequiredService<IOptionsMonitor<TOptions>>())));
        return this;
    }

    internal FlagsSettings Build(bool readerMode) =>
        FlagsSettings.Create(this, readerMode, _declarations, _rules, _ruleTypes, _liveOptions, _problems);

    internal void RegisterServices(IServiceCollection services)
    {
        foreach (var register in _services)
        {
            register(services);
        }
    }
}

/// <summary>The description, group and code default of a declared bool flag.</summary>
public sealed class AdminFlagDefinition
{
    /// <summary>A text for the admin page (or a resource key).</summary>
    public string? Description { get; set; }

    /// <summary>The group of the flag on the admin page.</summary>
    public string? Group { get; set; }

    /// <summary>
    /// The value that the admin page shows when no override and no configuration value exists. It is
    /// not put into the configuration; keep the default of the host in its options class.
    /// </summary>
    public bool? Default { get; set; }
}

/// <summary>What the start does when a later configuration source sets a declared key.</summary>
public enum AdminFeatureFlagLaterSources
{
    /// <summary>The start fails and names the key and the source.</summary>
    Fail = 0,

    /// <summary>The start logs a warning. For test hosts whose own sources come last.</summary>
    Warn = 1,
}
