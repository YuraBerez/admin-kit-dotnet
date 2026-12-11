using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>The catalog of declared flags and the rule evaluator, as a host uses them in its own tests.</summary>
public sealed class PublicTestingApiTests
{
    [Fact]
    public void The_catalog_lists_the_declared_flags()
    {
        var catalog = Catalog(f => f
            .AddFlag("Checkout:NewFlow", d =>
            {
                d.Public = true;
                d.Default = true;
                d.Description = "The new flow.";
                d.Group = "Checkout";
            })
            .AddString("Banner:Text", d => d.Default = "hi")
            .AddInteger("Search:Max")
            .AddNumber("Search:Ratio")
            .AddJson("Search:Config")
            .AddLiveOptions<TestOptions>("Checkout"));

        Assert.Equal(["Checkout:NewFlow", "Banner:Text", "Search:Max", "Search:Ratio", "Search:Config"], catalog.Flags.Select(f => f.Key));
        Assert.Equal(
            [AdminFeatureFlagValueType.Bool, AdminFeatureFlagValueType.Text, AdminFeatureFlagValueType.WholeNumber, AdminFeatureFlagValueType.DecimalNumber, AdminFeatureFlagValueType.Json],
            catalog.Flags.Select(f => f.ValueType));
        var flow = catalog.Flags[0];
        Assert.True(flow.IsPublic);
        Assert.Equal("true", flow.DefaultValue);
        Assert.Equal("The new flow.", flow.Description);
        Assert.Equal("Checkout", flow.Group);
        Assert.False(catalog.Flags[1].IsPublic);
        Assert.Equal([typeof(TestOptions)], catalog.LiveOptionsTypes);
        Assert.Null(catalog.DynamicKeys);
    }

    [Fact]
    public void The_catalog_finds_a_key_without_case()
    {
        var catalog = Catalog(f => f.AddFlag("Checkout:NewFlow"));

        Assert.Equal("Checkout:NewFlow", catalog.Find("checkout:newflow")?.Key);
        Assert.Null(catalog.Find("Other:Key"));
    }

    [Fact]
    public void The_catalog_shows_the_dynamic_key_settings()
    {
        var catalog = Catalog(f => f.AllowDynamicKeys(d => d.MaxKeys = 3));

        Assert.NotNull(catalog.DynamicKeys);
        Assert.Equal(3, catalog.DynamicKeys.MaxKeys);
        Assert.False(string.IsNullOrEmpty(catalog.DynamicKeys.Prefix));
    }

    [Fact]
    public async Task A_change_that_breaks_Requires_gives_an_error()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddFlag("Search:Suggestions").Requires("Checkout:NewFlow", "Search:Suggestions"));

        var result = await evaluator.EvaluateAsync("Checkout:NewFlow", "true", Config(), CancellationToken.None);

        Assert.False(result.IsAllowed);
        Assert.Equal(["Checkout:NewFlow needs Search:Suggestions to be on."], result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task The_configuration_gives_the_other_values()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddFlag("Search:Suggestions").Requires("Checkout:NewFlow", "Search:Suggestions"));

        var result = await evaluator.EvaluateAsync("checkout:newflow", "true", Config(("Search:Suggestions", "true")), CancellationToken.None);

        Assert.True(result.IsAllowed);
    }

    [Fact]
    public async Task A_host_rule_warning_is_returned()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddRule<WarnRule>());

        var on = await evaluator.EvaluateAsync("Checkout:NewFlow", "true", Config(), CancellationToken.None);
        var off = await evaluator.EvaluateAsync("Checkout:NewFlow", "false", Config(), CancellationToken.None);

        Assert.True(on.IsAllowed);
        Assert.Equal(["Check the payment page."], on.Warnings);
        Assert.Empty(off.Warnings);
    }

    [Fact]
    public async Task A_null_value_removes_the_override_so_the_configuration_applies()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddRule<ResetRule>());

        var result = await evaluator.EvaluateAsync("Checkout:NewFlow", null, Config(("Checkout:NewFlow", "true")), CancellationToken.None);

        Assert.Equal(["Reset to true."], result.Warnings);
    }

    [Fact]
    public async Task A_value_that_is_not_valid_for_the_type_is_an_error()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddRule<WarnRule>());

        var result = await evaluator.EvaluateAsync("Checkout:NewFlow", "maybe", Config(), CancellationToken.None);

        Assert.False(result.IsAllowed);
        Assert.Single(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task A_rule_that_throws_gives_the_failed_error()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddRule<ThrowingRule>());

        var result = await evaluator.EvaluateAsync("Checkout:NewFlow", "true", Config(), CancellationToken.None);

        Assert.Equal([FlagRuleRunner.RuleFailed], result.Errors);
    }

    [Fact]
    public async Task A_dynamic_key_is_evaluated_without_a_type_check()
    {
        var evaluator = Evaluator(f => f.AllowDynamicKeys().AddRule<DynamicRule>());
        var prefix = Catalog(f => f.AllowDynamicKeys()).DynamicKeys!.Prefix;

        var result = await evaluator.EvaluateAsync($"{prefix}:Promo", "x", Config(), CancellationToken.None);

        Assert.Equal(["Seen x."], result.Warnings);
    }

    [Fact]
    public async Task The_live_options_validators_run_as_on_the_admin_page()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddLiveOptions<TestOptions>("Checkout"));

        var refused = await evaluator.EvaluateAsync("Checkout:NewFlow", "true", Config(), CancellationToken.None);
        var allowed = await evaluator.EvaluateAsync("Checkout:NewFlow", "false", Config(), CancellationToken.None);

        Assert.False(refused.IsAllowed);
        Assert.Single(refused.Errors);
        Assert.Contains("The new flow is not allowed here.", refused.Errors[0], StringComparison.Ordinal);
        Assert.True(allowed.IsAllowed);
    }

    [Fact]
    public async Task An_error_that_the_state_already_has_does_not_block_a_change_of_another_key()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow").AddFlag("Search:Suggestions").AddFlag("Banner:Show").Requires("Checkout:NewFlow", "Search:Suggestions"));
        var configuration = Config(("Checkout:NewFlow", "true"));

        var other = await evaluator.EvaluateAsync("Banner:Show", "true", configuration, CancellationToken.None);
        var same = await evaluator.EvaluateAsync("Checkout:NewFlow", "true", configuration, CancellationToken.None);

        Assert.True(other.IsAllowed);
        Assert.Empty(other.Errors);
        Assert.True(same.IsAllowed);
    }

    [Fact]
    public async Task An_unknown_key_throws()
    {
        var evaluator = Evaluator(f => f.AddFlag("Checkout:NewFlow"));

        await Assert.ThrowsAsync<ArgumentException>(() => evaluator.EvaluateAsync("Other:Key", "true", Config(), CancellationToken.None));
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static FlagCatalog Catalog(Action<AdminFeatureFlagsBuilder> configure) => new(TestFlags.Settings(configure));

    private static FlagRuleEvaluator Evaluator(Action<AdminFeatureFlagsBuilder> configure)
    {
        var settings = TestFlags.Settings(configure);
        var services = new ServiceCollection();
        foreach (var type in settings.RuleTypes)
        {
            services.AddScoped(type);
        }

        services.AddSingleton<IValidateOptions<TestOptions>, NoNewFlowValidator>();
        var provider = services.BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var runner = new FlagRuleRunner(settings, scopes, TimeProvider.System, NullLogger<FlagRuleRunner>.Instance);
        return new FlagRuleEvaluator(settings, new FlagsConfigurationProvider(), runner, scopes);
    }

    private sealed class NoNewFlowValidator : IValidateOptions<TestOptions>
    {
        public ValidateOptionsResult Validate(string? name, TestOptions options) =>
            options.NewFlow ? ValidateOptionsResult.Fail("The new flow is not allowed here.") : ValidateOptionsResult.Success;
    }

    private sealed class WarnRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.IsOn("Checkout:NewFlow"))
            {
                context.Warning("Checkout:NewFlow", "Check the payment page.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ResetRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.Change is { IsReset: true })
            {
                context.Warning(context.Change.Key, $"Reset to {context.GetValue(context.Change.Key)}.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class DynamicRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.Change is { } change)
            {
                context.Warning(change.Key, $"Seen {change.Value}.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }
}
