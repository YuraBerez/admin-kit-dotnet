using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>
/// Plan 6 and 7: the rules and the checks of the service before the write. The write itself, the lock
/// and the audit run on the three databases (FeatureFlagSuite).
/// </summary>
public sealed class ServiceTests
{
    private const string Reason = "Ticket 42";

    // FF6
    [Fact]
    public async Task A_change_that_breaks_Requires_is_refused()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow").AddFlag("Search:Suggestions").Requires("Checkout:NewFlow", "Search:Suggestions"));

        var result = await service.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Refused, result.Status);
        Assert.Equal(["Checkout:NewFlow needs Search:Suggestions to be on."], result.Messages);
    }

    // FF8: an error that the current state already has does not block a change of another key.
    [Fact]
    public async Task An_old_error_does_not_block_another_key()
    {
        var service = Service(
            f => f.AddFlag("Checkout:NewFlow").AddFlag("Search:Suggestions").AddFlag("Banner:Show").Requires("Checkout:NewFlow", "Search:Suggestions"),
            lower: new Dictionary<string, string?> { ["Checkout:NewFlow"] = "true" });

        // The checks pass, so the service goes on to the write (the seam stops it: no database here).
        await Assert.ThrowsAsync<WriteReachedException>(() => service.SetAsync("Banner:Show", "true", null, Reason, false, CancellationToken.None));
    }

    // FF7
    [Fact]
    public async Task A_warning_needs_the_confirmation()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow").AddRule<WarnRule>());

        var result = await service.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.NeedsConfirmation, result.Status);
        Assert.Equal(["Check the payment page."], result.Messages);
    }

    [Fact]
    public async Task A_rule_that_throws_refuses_the_change()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow").AddRule<ThrowingRule>());

        var result = await service.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Refused, result.Status);
        Assert.Equal([FlagRuleRunner.RuleFailed], result.Messages);
    }

    [Fact]
    public async Task A_rule_that_does_not_end_times_out_and_refuses()
    {
        var time = new FakeTimeProvider();
        var settings = TestFlags.Settings(f => f.AddFlag("Checkout:NewFlow").AddRule<HangingRule>());
        var runner = Runner(settings, time);
        var state = new FlagsState(settings, new Dictionary<string, string>(), _ => null);

        var run = runner.RunAsync(state.With("Checkout:NewFlow", "true"), null, new ConfigurationBuilder().Build(), CancellationToken.None);
        await Task.Delay(20);
        time.Advance(FlagsSettings.RuleTimeout);

        var issue = Assert.Single(await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(issue.IsError);
    }

    [Fact]
    public async Task RequiresConfiguration_names_the_missing_key_and_never_a_value()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow").RequiresConfiguration("Checkout:NewFlow", "Payments:Endpoint", "Payments:Region"),
            lower: new Dictionary<string, string?> { ["Payments:Region"] = "eu-hidden" });

        var result = await service.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Refused, result.Status);
        Assert.Equal(["Checkout:NewFlow needs the configuration value Payments:Endpoint."], result.Messages);
    }

    // FF5
    [Theory]
    [InlineData("Checkout:NewFlow", "true", "")]
    [InlineData("Checkout:NewFlow", "true", "   ")]
    [InlineData("Checkout:NewFlow", "maybe", Reason)]
    public async Task Bad_input_is_invalid(string key, string value, string reason)
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow"));

        var result = await service.SetAsync(key, value, null, reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task A_reason_longer_than_1000_characters_and_an_undeclared_key_are_refused()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow"));

        Assert.Equal(FlagChangeStatus.Invalid, (await service.SetAsync("Checkout:NewFlow", "true", null, new string('x', 1001), false, CancellationToken.None)).Status);
        Assert.Equal(FlagChangeStatus.NotFound, (await service.SetAsync("Logging:LogLevel", "true", null, Reason, false, CancellationToken.None)).Status);
    }

    // FF20: the version that the page showed must be the version of the fresh read.
    [Fact]
    public async Task An_old_version_is_a_conflict()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow"), rows: [TestFlags.Row("Checkout:NewFlow", "true", version: 3)]);

        Assert.Equal(FlagChangeStatus.Conflict, (await service.SetAsync("Checkout:NewFlow", "false", 2, Reason, false, CancellationToken.None)).Status);
        Assert.Equal(FlagChangeStatus.Conflict, (await service.SetAsync("Checkout:NewFlow", "false", null, Reason, false, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task A_reset_without_an_override_is_invalid()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow"));

        Assert.Equal(FlagChangeStatus.Invalid, (await service.ResetAsync("Checkout:NewFlow", null, Reason, false, CancellationToken.None)).Status);
    }

    // FF21
    [Fact]
    public async Task A_value_that_fails_the_options_validation_is_refused()
    {
        var service = Service(
            f => f.AddFlag("Checkout:NewFlow").AddFlag("Search:Suggestions").AddLiveOptions<TestOptions>("Checkout"),
            services: s => s.AddOptions<TestOptions>().BindConfiguration("Checkout")
                .Validate(o => !o.NewFlow, "NewFlow cannot be on in this test."));

        var result = await service.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, result.Status);
        Assert.Equal(["NewFlow cannot be on in this test."], result.Messages);
        await Assert.ThrowsAsync<WriteReachedException>(() => service.SetAsync("Search:Suggestions", "true", null, Reason, false, CancellationToken.None));
    }

    [Fact]
    public async Task Data_annotations_of_live_options_run_on_the_candidate()
    {
        var service = Service(
            f => f.AddFlag("Limits:Strict").AddLiveOptions<LimitOptions>("Limits"),
            lower: new Dictionary<string, string?> { ["Limits:Name"] = "" },
            services: s => s.AddOptions<LimitOptions>().BindConfiguration("Limits").ValidateDataAnnotations());

        var result = await service.SetAsync("Limits:Strict", "true", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Invalid, result.Status);
    }

    // Q10, FF15
    [Fact]
    public async Task The_row_of_a_key_that_is_not_declared_can_be_reset()
    {
        var store = new MemoryFlagStore();
        store.Add(TestFlags.Row("Old:Flag", "true", version: 2));
        var service = Service(f => f.AddFlag("Checkout:NewFlow"), rows: [.. store.Rows], reader: store, writer: store);

        var result = await service.ResetAsync("Old:Flag", 2, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Saved, result.Status);
        var write = Assert.Single(store.Writes);
        Assert.Equal(("Old:Flag", (string?)null, "flags.reset", "feature_flag"), (write.StoredKey, write.Value, write.Audit.Action, write.Audit.TargetType));
        Assert.Null(write.Declaration);
    }

    [Theory]
    [InlineData(1, "Ticket 42", "Conflict")]
    [InlineData(null, "Ticket 42", "Conflict")]
    [InlineData(2, "  ", "Invalid")]
    public async Task A_reset_of_an_undeclared_row_checks_the_version_and_the_reason(int? version, string reason, string expected)
    {
        var store = new MemoryFlagStore();
        store.Add(TestFlags.Row("Old:Flag", "true", version: 2));
        var service = Service(f => f.AddFlag("Checkout:NewFlow"), reader: store, writer: store);

        var result = await service.ResetAsync("Old:Flag", version, reason, false, CancellationToken.None);

        Assert.Equal(expected, result.Status.ToString());
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task A_reset_of_a_key_with_no_row_and_no_declaration_is_not_found()
    {
        var store = new MemoryFlagStore();
        var service = Service(f => f.AddFlag("Checkout:NewFlow"), reader: store, writer: store);

        var result = await service.ResetAsync("Old:Flag", null, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.NotFound, result.Status);
    }

    [Fact]
    public void UseStrings_keeps_the_marker_type_for_the_page()
    {
        var settings = TestFlags.Settings(f => f.UseStrings<ServiceTests>().AddFlag("Checkout:NewFlow"));

        Assert.Equal(typeof(ServiceTests), settings.StringsType);
        Assert.Null(TestFlags.Settings(f => f.AddFlag("Checkout:NewFlow")).StringsType);
    }

    // FF10
    [Fact]
    public async Task Every_method_checks_its_permission_first()
    {
        var authorization = new TestAuthorization();
        var service = Service(f => f.AddFlag("Checkout:NewFlow"), authorization: authorization);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.ListAsync(CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.ResetAsync("Not:Declared", null, "", false, CancellationToken.None));

        Assert.Equal([FlagsPermissions.View, FlagsPermissions.Manage, FlagsPermissions.Manage], authorization.Checked);
    }

    // FF1, FF15, FF16
    [Fact]
    public async Task List_shows_values_sources_ignored_rows_and_rule_issues()
    {
        var service = Service(
            f => f.AddFlag("Checkout:NewFlow").AddFlag("Search:Suggestions", d => d.Default = true).AddFlag("Banner:Show")
                .Requires("Checkout:NewFlow", "Banner:Show"),
            lower: new Dictionary<string, string?> { ["Banner:Show"] = "maybe" },
            rows: [TestFlags.Row("Checkout:NewFlow", "true", version: 4), TestFlags.Row("Search:Suggestions", "7", type: "integer"), TestFlags.Row("Old:Flag", "true")]);

        var list = await service.ListAsync(CancellationToken.None);

        Assert.True(list.OverridesReadable);
        var flow = list.Rows.Single(r => r.Declaration.Key == "Checkout:NewFlow");
        Assert.Equal(("true", FlagSource.Override, 4), (flow.Value, flow.Source, flow.Override!.Version));
        Assert.Contains(flow.Issues, i => i.IsError);
        var suggestions = list.Rows.Single(r => r.Declaration.Key == "Search:Suggestions");
        Assert.Equal((FlagSource.CodeDefault, FlagIgnoreCause.TypeChanged), (suggestions.Source, suggestions.Ignored));
        Assert.False(list.Rows.Single(r => r.Declaration.Key == "Banner:Show").ConfigurationValueValid);
        Assert.Equal("Old:Flag", Assert.Single(list.NotDeclared).Row.Key);
    }

    [Fact]
    public async Task List_without_a_database_shows_the_configuration_values()
    {
        var service = Service(f => f.AddFlag("Checkout:NewFlow"),
            lower: new Dictionary<string, string?> { ["Checkout:NewFlow"] = "false" },
            reader: new FakeReader(_ => throw new InvalidOperationException("down")));

        var list = await service.ListAsync(CancellationToken.None);

        Assert.False(list.OverridesReadable);
        Assert.Equal(("false", FlagSource.Configuration), (list.Rows[0].Value, list.Rows[0].Source));
    }

    private static FlagsService Service(
        Action<AdminFeatureFlagsBuilder> configure,
        IDictionary<string, string?>? lower = null,
        FlagRow[]? rows = null,
        IFlagRowReader? reader = null,
        Action<IServiceCollection>? services = null,
        TestAuthorization? authorization = null,
        IFlagWriter? writer = null)
    {
        var flags = new AdminFeatureFlagsBuilder();
        configure(flags);
        var settings = flags.Build(readerMode: false);
        Assert.Empty(settings.Problems);
        var (root, provider) = TestFlags.Configuration(lower);
        var collection = new ServiceCollection();
        collection.AddSingleton<IConfiguration>(root);
        services?.Invoke(collection);
        flags.RegisterServices(collection);
        var container = collection.BuildServiceProvider();
        reader ??= new FakeReader(rows ?? []);
        var time = new FakeTimeProvider();
        var configuration = new FlagsConfiguration(root, provider);
        var runner = Runner(settings, time, container);
        var service = new FlagsService(
            authorization ?? new TestAuthorization(FlagsPermissions.View, FlagsPermissions.Manage),
            settings,
            reader,
            configuration,
            runner,
            new FlagChecks(settings, configuration, runner, container),

            // Without a writer the tests end before the write (FeatureFlagSuite covers the database write).
            writer!,
            TestFlags.Poller(settings, reader, provider, root, time),
            NullLogger<FlagsService>.Instance);
        service.BeforeWrite = _ => throw new WriteReachedException();
        return service;
    }

    private static FlagRuleRunner Runner(FlagsSettings settings, TimeProvider time, IServiceProvider? services = null)
    {
        if (services is null)
        {
            var collection = new ServiceCollection();
            foreach (var type in settings.RuleTypes)
            {
                collection.AddScoped(type);
            }

            services = collection.BuildServiceProvider();
        }

        return new FlagRuleRunner(settings, services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<FlagRuleRunner>.Instance);
    }

    private sealed class WriteReachedException : Exception;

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

    private sealed class ThrowingRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("broken rule");
    }

    private sealed class HangingRule : IAdminFeatureFlagRule
    {
        public async ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken) =>
            await new TaskCompletionSource().Task;
    }
}

public sealed class LimitOptions
{
    public bool Strict { get; set; }

    [Required]
    public string? Name { get; set; }
}
