using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>
/// The preview of a set and a reset: every step up to the checks and the rules runs, and nothing after them:
/// no write hook, no writer call, no poller apply, no audit entry (the audit entry is part of the write).
/// </summary>
public sealed class PreviewTests
{
    private const string Reason = "Ticket 42";
    private const string Dynamic = "RemoteConfig:Promo";

    public static TheoryData<string> Cases =>
    [
        "declared_set",
        "declared_set_with_warning",
        "declared_reset",
        "dynamic_set",
        "undeclared_reset",
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_preview_calls_no_hook_writer_poller_or_audit_and_the_write_calls_each_once(string name)
    {
        var preview = await RunAsync(name, preview: true);
        var write = await RunAsync(name, preview: false);

        Assert.Equal(FlagChangeStatus.Preview, preview.Result.Status);
        Assert.Equal((0, 0, 0), (preview.Hooks, preview.Store.Writes.Count, preview.Audits));
        Assert.Null(preview.Poller.Last);
        Assert.Equal(preview.Rows, preview.Store.Rows.Select(r => (r.Key, r.Value, r.Version)).Order().ToList());
        Assert.NotNull(preview.Result.Before);
        Assert.NotNull(preview.Result.After);

        Assert.Equal(FlagChangeStatus.Saved, write.Result.Status);
        // The undeclared reset has no write hook and no poller apply (the row is not in the configuration).
        Assert.Equal((name == "undeclared_reset" ? 0 : 1, 1, 1), (write.Hooks, write.Store.Writes.Count, write.Audits));
        if (name != "undeclared_reset")
        {
            Assert.NotNull(write.Poller.Last);
        }

        Assert.Equal(preview.Result.After, write.Result.After);
        Assert.Equal(preview.Result.Before, write.Result.Before);
    }

    [Fact]
    public async Task A_preview_shows_a_change_with_warnings_that_the_write_would_hold_for_confirmation()
    {
        var preview = await RunAsync("declared_set_with_warning", preview: true, confirmWarnings: false);
        var write = await RunAsync("declared_set_with_warning", preview: false, confirmWarnings: false);

        Assert.Equal(FlagChangeStatus.Preview, preview.Result.Status);
        Assert.Equal(1, preview.Result.WarningCount);
        Assert.Equal("true", preview.Result.After!.Value);
        Assert.Equal(FlagChangeStatus.NeedsConfirmation, write.Result.Status);
        Assert.Equal((FlagChangeCodes.RuleWarning, 1), (write.Result.Code, write.Result.WarningCount));
        Assert.Empty(write.Store.Writes);
    }

    [Fact]
    public async Task A_preview_runs_the_rules_of_the_host_so_they_must_be_free_of_side_effects()
    {
        CountingRule.Calls = 0;

        await RunAsync("declared_set", preview: true);

        Assert.True(CountingRule.Calls > 0);
    }

    [Fact]
    public async Task A_preview_gives_the_same_refusal_as_the_write()
    {
        var parts = Build(null, new MemoryFlagStore(), _ => { });

        var bad = await parts.Flags.SetAsync("Checkout:NewFlow", "maybe", null, Reason, false, preview: true, CancellationToken.None);
        var reason = await parts.Flags.SetAsync("Checkout:NewFlow", "true", null, " ", false, preview: true, CancellationToken.None);
        var stale = await parts.Flags.SetAsync("Checkout:NewFlow", "true", 5, Reason, false, preview: true, CancellationToken.None);
        var undeclared = await parts.Flags.SetAsync("Not:Declared", "true", null, Reason, false, preview: true, CancellationToken.None);
        var noOverride = await parts.Flags.ResetAsync("Checkout:NewFlow", null, Reason, false, preview: true, CancellationToken.None);
        var needsMfa = Build(new PageAccess(manage: true, mfa: false), new MemoryFlagStore(), _ => { });

        Assert.Equal((FlagChangeStatus.Invalid, FlagChangeCodes.ValueNotValid), (bad.Status, bad.Code));
        Assert.Equal((FlagChangeStatus.Invalid, FlagChangeCodes.ReasonRequired), (reason.Status, reason.Code));
        Assert.Equal((FlagChangeStatus.Conflict, FlagChangeCodes.VersionMismatch), (stale.Status, stale.Code));
        Assert.Equal((FlagChangeStatus.NotFound, FlagChangeCodes.NotDeclared), (undeclared.Status, undeclared.Code));
        Assert.Equal((FlagChangeStatus.Invalid, FlagChangeCodes.NoOverride), (noOverride.Status, noOverride.Code));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => needsMfa.Flags.SetAsync("Checkout:NewFlow", "true", null, Reason, false, preview: true, CancellationToken.None));
    }

    [Fact]
    public async Task Each_stop_has_a_code_and_the_preview_overloads_leave_the_page_methods_as_they_were()
    {
        var store = new MemoryFlagStore();
        store.Add(TestFlags.Row("Checkout:NewFlow", "true", version: 3));
        var parts = Build(null, store, _ => { });

        var saved = await parts.Flags.SetAsync("Checkout:NewFlow", "false", 3, Reason, false, CancellationToken.None);
        var conflict = await parts.Flags.SetAsync("Checkout:NewFlow", "true", 3, Reason, false, CancellationToken.None);
        store.ConflictNext = true;
        var raced = await parts.Flags.SetAsync("Checkout:NewFlow", "true", 4, Reason, false, CancellationToken.None);

        Assert.Equal(FlagChangeStatus.Saved, saved.Status);
        Assert.Null(saved.Code);
        Assert.Equal(("true", "false"), (saved.Before!.Value, saved.After!.Value));
        Assert.Equal(FlagChangeCodes.VersionMismatch, conflict.Code);
        Assert.Equal(FlagChangeCodes.ConcurrentChange, raced.Code);
    }

    [Fact]
    public async Task A_failed_options_validation_and_a_rule_error_have_their_codes_and_keep_their_texts_for_the_page()
    {
        var options = Build(
            null,
            new MemoryFlagStore(),
            s => s.AddOptions<TestOptions>().BindConfiguration("Checkout").Validate(o => !o.NewFlow, "NewFlow cannot be on."),
            f => f.AddLiveOptions<TestOptions>("Checkout"));
        var rule = Build(null, new MemoryFlagStore(), _ => { }, f => f.AddFlag("Needs:Flag").Requires("Needs:Flag", "Checkout:NewFlow"));

        var invalid = await options.Flags.SetAsync("Checkout:NewFlow", "true", null, Reason, false, CancellationToken.None);
        var refused = await rule.Flags.SetAsync("Needs:Flag", "true", null, Reason, false, CancellationToken.None);

        Assert.Equal((FlagChangeStatus.Invalid, FlagChangeCodes.OptionsInvalid), (invalid.Status, invalid.Code));
        Assert.Equal(["NewFlow cannot be on."], invalid.Messages);
        Assert.Equal((FlagChangeStatus.Refused, FlagChangeCodes.RuleError), (refused.Status, refused.Code));
        Assert.NotEmpty(refused.Messages);
    }

    [Fact]
    public async Task A_dynamic_key_reset_and_a_quota_stop_have_their_codes()
    {
        var store = new MemoryFlagStore();
        store.Add(TestFlags.Row(Dynamic, "x", "string", "dynamic", 1, new DynamicSchema(FlagValueType.String, FlagLimits.None, null, false).ToJson()));
        var parts = Build(null, store, _ => { }, f => f.AllowDynamicKeys(d => d.MaxTotalBytes = 64 * 1024));
        store.Add(TestFlags.Row("RemoteConfig:Big", new string('x', 64 * 1024 - 10), "string", "dynamic", 1, new DynamicSchema(FlagValueType.String, new FlagLimits(MaxLength: 16 * 1024), null, false).ToJson()));

        var reset = await parts.Flags.ResetAsync(Dynamic, 1, Reason, false, CancellationToken.None);
        var quota = await parts.Flags.SetAsync(Dynamic, new string('y', 20), 1, Reason, false, CancellationToken.None);

        Assert.Equal((FlagChangeStatus.Invalid, FlagChangeCodes.DynamicReset), (reset.Status, reset.Code));
        Assert.Equal((FlagChangeStatus.Invalid, FlagChangeCodes.Quota), (quota.Status, quota.Code));
    }

    private sealed record Run(FlagChangeResult Result, MemoryFlagStore Store, FlagsPoller Poller, int Hooks, int Audits, List<(string, string, int)> Rows);

    private static async Task<Run> RunAsync(string name, bool preview, bool confirmWarnings = true)
    {
        var store = new MemoryFlagStore();
        Action<AdminFeatureFlagsBuilder> declare = f => f.AddRule<CountingRule>();
        if (name == "declared_reset")
        {
            store.Add(TestFlags.Row("Checkout:NewFlow", "true", version: 2));
        }

        if (name == "dynamic_set")
        {
            store.Add(TestFlags.Row(Dynamic, "old", "string", "dynamic", 1, new DynamicSchema(FlagValueType.String, FlagLimits.None, null, false).ToJson()));
            declare = f => f.AllowDynamicKeys();
        }

        if (name == "undeclared_reset")
        {
            store.Add(TestFlags.Row("Old:Flag", "true", version: 2));
        }

        var parts = Build(null, store, _ => { }, declare, rule: name == "declared_set_with_warning");
        var hooks = 0;
        parts.Flags.BeforeWrite = _ =>
        {
            hooks++;
            return Task.CompletedTask;
        };
        var rows = store.Rows.Select(r => (r.Key, r.Value, r.Version)).Order().ToList();
        var result = name switch
        {
            "declared_set" => await parts.Flags.SetAsync("Checkout:NewFlow", "true", null, Reason, confirmWarnings, preview, CancellationToken.None),
            "declared_set_with_warning" => await parts.Flags.SetAsync("Checkout:Warn", "true", null, Reason, confirmWarnings, preview, CancellationToken.None),
            "declared_reset" => await parts.Flags.ResetAsync("Checkout:NewFlow", 2, Reason, confirmWarnings, preview, CancellationToken.None),
            "dynamic_set" => await parts.Flags.SetAsync(Dynamic, "new", 1, Reason, confirmWarnings, preview, CancellationToken.None),
            "undeclared_reset" => await parts.Flags.ResetAsync("Old:Flag", 2, Reason, confirmWarnings, preview, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        return new Run(result, store, parts.Poller, hooks, store.Writes.Count(w => w.Audit is not null), rows);
    }

    private static FlagParts Build(PageAccess? access, MemoryFlagStore store, Action<IServiceCollection> services, Action<AdminFeatureFlagsBuilder>? declare = null, bool rule = false)
    {
        var flags = new AdminFeatureFlagsBuilder();
        flags.AddFlag("Checkout:NewFlow").AddFlag("Checkout:Warn");
        declare?.Invoke(flags);
        if (rule)
        {
            flags.AddRule<WarnRule>();
        }

        var settings = flags.Build(readerMode: false);
        Assert.Empty(settings.Problems);
        IAdminAuthorization authorization = access is not null ? access : new TestAuthorization(FlagsPermissions.View, FlagsPermissions.Manage);
        return PageHarness.Parts(settings, flags, store, authorization, null, services);
    }

    private sealed class WarnRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.IsOn("Checkout:Warn"))
            {
                context.Warning("Checkout:Warn", "Check the payment page.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class CountingRule : IAdminFeatureFlagRule
    {
        public static int Calls;

        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return ValueTask.CompletedTask;
        }
    }
}
