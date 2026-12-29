using AdminKit.FeatureFlags;
using AdminKit.FeatureFlags.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>The states of the feature flags page (plan 8, FF1, FF2, FF4 to FF8, FF10, FF11, FF15, FF16, FF20).</summary>
public sealed class FlagsPageTests : BunitContext, IAsyncLifetime
{
    private const string Flow = "Checkout:NewFlow";
    private const string Suggestions = "Search:Suggestions";

    private readonly MemoryFlagStore _store = new();
    private PageAccess _access = new(manage: true);
    private AdminFeatureFlagsBuilder _flags = new();
    private IDictionary<string, string?>? _lower;

    public FlagsPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddOptions<AdminKitOptions>();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are async-disposable; the synchronous dispose of the container refuses them.
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    private void Declare(Action<AdminFeatureFlagsBuilder> configure) => configure(_flags);

    private IRenderedComponent<FlagsPage> RenderPage()
    {
        var settings = _flags.Build(readerMode: false);
        Assert.Empty(settings.Problems);
        Services.AddSingleton(settings);
        Services.AddSingleton<IAdminAuthorization>(_access);
        RegisterParts(settings);
        var page = Render<FlagsPage>();
        page.WaitForState(() => page.FindAll(".adminkit-flags-loading").Count == 0);
        return page;
    }

    private void RegisterParts(FlagsSettings settings)
    {
        Services.AddScoped(_ => PageHarness.Parts(settings, _flags, _store, _access, _lower));
        Services.AddScoped(sp => sp.GetRequiredService<FlagParts>().Flags);
        Services.AddScoped(sp => sp.GetRequiredService<FlagParts>().Dynamic);
    }

    // The table row (tr) that holds the cells of one key.
    private static AngleSharp.Dom.IElement RowOf(IRenderedComponent<FlagsPage> page, string key) =>
        page.FindAll("tbody tr").Single(r => r.QuerySelector($"[data-flag-key='{key}']") is not null);

    private static void Type(IRenderedComponent<FlagsPage> page, string reason) =>
        page.Find(".adminkit-flags-reason textarea").Input(reason);

    private static void Row(IRenderedComponent<FlagsPage> page, string key, string button) =>
        page.Find($"[data-flag-key='{key}'] [data-action='flags-{button}']").Click();

    private static void Save(IRenderedComponent<FlagsPage> page) => page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

    // FF1
    [Fact]
    public void Each_row_shows_the_value_and_where_it_comes_from()
    {
        Declare(f => f
            .AddFlag(Flow, d => { d.Description = "New checkout pages"; d.Group = "Checkout"; })
            .AddFlag(Suggestions, d => d.Default = true)
            .AddFlag("Banner:Show"));
        _lower = new Dictionary<string, string?> { [Flow] = "false" };

        var page = RenderPage();

        var flow = RowOf(page, Flow);
        Assert.Equal("Off", flow.QuerySelector(".adminkit-flags-value")!.TextContent);
        Assert.Equal("Configuration", flow.QuerySelector(".adminkit-flags-source")!.TextContent);
        Assert.Equal("New checkout pages", flow.QuerySelector(".adminkit-flags-description")!.TextContent);
        Assert.Equal("Code default", page.Find($"[data-flag-key='{Suggestions}'] .adminkit-flags-source").TextContent);
        Assert.Equal("On", page.Find($"[data-flag-key='{Suggestions}'] .adminkit-flags-value").TextContent);
        Assert.Equal(("Not set", "Not set"), (page.Find("[data-flag-key='Banner:Show'] .adminkit-flags-value").TextContent, page.Find("[data-flag-key='Banner:Show'] .adminkit-flags-source").TextContent));
        Assert.Equal(["Checkout", "Other"], page.FindAll(".adminkit-flags-group").Select(g => g.TextContent));
    }

    [Fact]
    public void Rows_are_sorted_by_key_inside_a_group_and_the_filter_matches_key_and_description()
    {
        Declare(f => f.AddFlag("B:Two", d => d.Description = "second feature").AddFlag("A:One", d => d.Description = "first feature").AddFlag("C:Three"));

        var page = RenderPage();

        Assert.Equal(["A:One", "B:Two", "C:Three"], page.FindAll(".adminkit-flags-key").Select(k => k.TextContent));
        page.Find(".adminkit-flags-filter input").Input("SECOND");
        Assert.Equal(["B:Two"], page.FindAll(".adminkit-flags-key").Select(k => k.TextContent));
        page.Find(".adminkit-flags-filter input").Input("c:thr");
        Assert.Equal(["C:Three"], page.FindAll(".adminkit-flags-key").Select(k => k.TextContent));
    }

    [Fact]
    public void A_host_with_no_declarations_gets_the_empty_text_and_the_guide_link()
    {
        var page = RenderPage();

        Assert.Contains("No feature flags are declared.", page.Find(".adminkit-flags-empty").TextContent, StringComparison.Ordinal);
        Assert.EndsWith("docs/feature-flags.md", page.Find(".adminkit-flags-empty a").GetAttribute("href"), StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-flags-filter"));
    }

    [Fact]
    public async Task The_page_shows_a_skeleton_while_it_loads()
    {
        Declare(f => f.AddFlag(Flow));
        _store.Gate = new TaskCompletionSource();
        var settings = _flags.Build(readerMode: false);
        Services.AddSingleton(settings);
        Services.AddSingleton<IAdminAuthorization>(_access);
        RegisterParts(settings);

        var page = Render<FlagsPage>();

        Assert.Single(page.FindAll(".adminkit-flags-loading"));
        Assert.Empty(page.FindAll("tbody tr"));
        _store.Gate.SetResult();
        await page.WaitForStateAsync(() => page.FindAll("tbody tr").Count == 1);
        Assert.Empty(page.FindAll(".adminkit-flags-loading"));
    }

    [Fact]
    public void A_database_that_cannot_be_read_shows_the_alert_and_turns_the_controls_off()
    {
        Declare(f => f.AddFlag(Flow));
        _lower = new Dictionary<string, string?> { [Flow] = "true" };
        _store.Unreadable = true;

        var page = RenderPage();

        Assert.Contains("The overrides cannot be read", page.Find(".adminkit-flags-not-readable").TextContent, StringComparison.Ordinal);
        Assert.Equal("On", page.Find(".adminkit-flags-value").TextContent);
        Assert.Empty(page.FindAll("[data-action='flags-edit']"));
        Assert.Empty(page.FindAll("[data-action='flags-reset']"));

        _store.Unreadable = false;
        page.Find("[data-action='flags-retry']").Click();

        Assert.Empty(page.FindAll(".adminkit-flags-not-readable"));
        Assert.Single(page.FindAll("[data-action='flags-edit']"));
    }

    [Fact]
    public void An_override_row_shows_the_configuration_value_who_changed_it_and_when()
    {
        Declare(f => f.AddFlag(Flow));
        _lower = new Dictionary<string, string?> { [Flow] = "false" };
        _store.Add(TestFlags.Row(Flow, "true"));

        var page = RenderPage();

        var row = RowOf(page, Flow);
        Assert.Equal("Override", row.QuerySelector(".adminkit-flags-source")!.TextContent);
        Assert.Equal("Configuration: Off", row.QuerySelector(".adminkit-flags-lower")!.TextContent);
        Assert.Equal("admin-1 at 1970-01-01 00:00 UTC", row.QuerySelector(".adminkit-flags-changed")!.TextContent);
    }

    // FF16, FF27
    [Fact]
    public void An_ignored_row_shows_the_cause_and_offers_only_the_reset()
    {
        Declare(f => f.AddFlag(Flow).AddFlag(Suggestions));
        _store.Add(TestFlags.Row(Flow, "7", type: "integer", version: 3));
        _store.Add(TestFlags.Row(Suggestions, "maybe", version: 5));

        var page = RenderPage();

        Assert.Equal("Ignored (type changed)", page.Find($"[data-flag-key='{Flow}'] .adminkit-flags-source").TextContent);
        Assert.Equal("Ignored (value not valid)", page.Find($"[data-flag-key='{Suggestions}'] .adminkit-flags-source").TextContent);
        Assert.Empty(page.FindAll("[data-action='flags-edit']"));
        Row(page, Flow, "reset");
        Type(page, "Clean up");
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Equal((Flow, (string?)null), (write.StoredKey, write.Value));
        Assert.Empty(page.FindAll($"[data-flag-key='{Flow}'] [data-action='flags-reset']"));
    }

    [Fact]
    public void A_configuration_value_that_is_not_a_flag_value_shows_a_warning()
    {
        Declare(f => f.AddFlag(Flow));
        _lower = new Dictionary<string, string?> { [Flow] = "maybe" };

        var page = RenderPage();

        Assert.Equal("maybe", page.Find(".adminkit-flags-value").TextContent);
        Assert.Contains("not a valid", page.Find(".adminkit-flags-config-invalid").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_error_shows_under_the_row()
    {
        Declare(f => f.AddFlag(Flow).AddFlag(Suggestions).Requires(Flow, Suggestions));
        _lower = new Dictionary<string, string?> { [Flow] = "true" };

        var page = RenderPage();

        Assert.Contains("needs", page.Find(".adminkit-flags-issue-error").TextContent, StringComparison.Ordinal);
    }

    // FF15
    [Fact]
    public void Overrides_of_keys_that_are_not_declared_are_listed_with_the_reset_only()
    {
        Declare(f => f.AddFlag(Flow));
        _store.Add(TestFlags.Row("Old:Flag", "true", version: 2));

        var page = RenderPage();

        Assert.Contains("not declared", page.Find(".adminkit-flags-removed-title").TextContent, StringComparison.Ordinal);
        Assert.Contains("Old:Flag", page.Find(".adminkit-flags-removed tbody tr").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-flags-removed tbody tr [data-action='flags-edit']"));
        page.Find("[data-action='flags-removed-reset']").Click();
        Type(page, "Removed flag");
        Save(page);

        Assert.Empty(page.FindAll(".adminkit-flags-removed tbody tr"));
        Assert.Equal("Old:Flag", Assert.Single(_store.Writes).Audit.TargetId);
    }

    // FF10, FF11
    [Fact]
    public void A_view_only_admin_sees_no_control()
    {
        Declare(f => f.AddFlag(Flow));
        _store.Add(TestFlags.Row(Flow, "true"));
        _store.Add(TestFlags.Row("Old:Flag", "true"));
        _access = new PageAccess(manage: false);

        var page = RenderPage();

        Assert.Single(page.FindAll(".adminkit-flags-key"));
        Assert.Empty(page.FindAll("[data-action='flags-edit']"));
        Assert.Empty(page.FindAll("[data-action='flags-reset']"));
        Assert.Empty(page.FindAll("[data-action='flags-removed-reset']"));
        Assert.Empty(page.FindAll(".adminkit-flags-step-up"));
    }

    // FF10
    [Fact]
    public void A_session_without_mfa_sees_the_controls_and_gets_the_step_up_link_on_use()
    {
        Declare(f => f.AddFlag(Flow));
        _access = new PageAccess(manage: true, mfa: false);

        var page = RenderPage();

        Assert.Single(page.FindAll("[data-action='flags-edit']"));
        Assert.Empty(page.FindAll(".adminkit-flags-step-up"));
        Row(page, Flow, "edit");

        Assert.Empty(page.FindAll(".adminkit-flags-panel"));
        Assert.StartsWith("step-up?ReturnUrl=", page.Find(".adminkit-flags-step-up a").GetAttribute("href"), StringComparison.Ordinal);
    }

    // FF2
    [Fact]
    public void A_change_needs_a_reason_and_then_shows_as_an_override()
    {
        Declare(f => f.AddFlag(Flow));
        _lower = new Dictionary<string, string?> { [Flow] = "false" };
        var page = RenderPage();

        Row(page, Flow, "edit");
        Assert.Contains("Applies now: Off (Configuration)", page.Find(".adminkit-flags-panel-state").TextContent, StringComparison.Ordinal);
        Assert.True(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        page.Find(".adminkit-flags-switch input").Change(true);
        Assert.True(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        Type(page, "  Launch  ");
        Assert.False(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Equal(("true", "Launch", "flags.set"), (write.Value, write.Reason, write.Audit.Action));
        Assert.Empty(page.FindAll(".adminkit-flags-panel"));
        Assert.Equal("Saved. Other processes apply it within 35 seconds.", page.Find(".adminkit-flags-message").TextContent.Trim());
        Assert.Equal("On", page.Find($"[data-flag-key='{Flow}'] .adminkit-flags-value").TextContent);
        Assert.Equal("Override", page.Find($"[data-flag-key='{Flow}'] .adminkit-flags-source").TextContent);
    }

    [Fact]
    public void Cancel_closes_the_panel_and_writes_nothing()
    {
        Declare(f => f.AddFlag(Flow));
        var page = RenderPage();

        Row(page, Flow, "edit");
        page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button-quiet").Click();

        Assert.Empty(page.FindAll(".adminkit-flags-panel"));
        Assert.Empty(_store.Writes);
    }

    // FF4
    [Fact]
    public void A_reset_shows_the_value_after_it_and_removes_the_override()
    {
        Declare(f => f.AddFlag(Flow));
        _lower = new Dictionary<string, string?> { [Flow] = "false" };
        _store.Add(TestFlags.Row(Flow, "true", version: 2));
        var page = RenderPage();

        Row(page, Flow, "reset");
        Assert.Contains("After the reset: Off (Configuration)", page.Find(".adminkit-flags-panel-state").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-flags-switch"));
        Type(page, "Back to the default");
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Equal(("flags.reset", (string?)null), (write.Audit.Action, write.Value));
        Assert.Equal("Configuration", page.Find($"[data-flag-key='{Flow}'] .adminkit-flags-source").TextContent);
    }

    // FF6
    [Fact]
    public void A_rule_error_blocks_Save_until_the_value_changes()
    {
        Declare(f => f.AddFlag(Flow).AddFlag(Suggestions).Requires(Flow, Suggestions));
        var page = RenderPage();

        Row(page, Flow, "edit");
        page.Find(".adminkit-flags-switch input").Change(true);
        Type(page, "Launch");
        Save(page);

        Assert.Contains("needs", page.Find(".adminkit-flags-panel-error").TextContent, StringComparison.Ordinal);
        Assert.True(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        Assert.Empty(_store.Writes);
        page.Find(".adminkit-flags-switch input").Change(false);
        Assert.Empty(page.FindAll(".adminkit-flags-panel-error"));
        Assert.False(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
    }

    // FF7
    [Fact]
    public void A_warning_needs_the_understand_check_box_before_the_save()
    {
        Declare(f => f.AddFlag(Flow).AddRule<WarnRule>());
        var page = RenderPage();

        Row(page, Flow, "edit");
        page.Find(".adminkit-flags-switch input").Change(true);
        Type(page, "Launch");
        Save(page);

        Assert.Equal("Check the payment page.", page.Find(".adminkit-flags-panel-warning").TextContent);
        Assert.True(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        page.Find(".adminkit-flags-understand input").Change(true);
        Assert.False(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Contains("Check the payment page.", System.Text.Json.JsonSerializer.Serialize(write.Audit.After), StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".adminkit-flags-panel"));
    }

    // FF20
    [Fact]
    public void A_conflict_loads_the_row_again_and_keeps_the_typed_text()
    {
        Declare(f => f.AddFlag(Flow));
        var page = RenderPage();
        Row(page, Flow, "edit");
        page.Find(".adminkit-flags-switch input").Change(true);
        Type(page, "Launch");
        _store.Add(TestFlags.Row(Flow, "false", version: 4));

        Save(page);

        Assert.Equal("Another admin changed this value. The row was loaded again.", page.Find(".adminkit-flags-panel-notice").TextContent);
        Assert.Equal("Launch", page.Find(".adminkit-flags-reason textarea").GetAttribute("value") ?? page.Find(".adminkit-flags-reason textarea").TextContent);
        Assert.Equal("Override", page.Find($"[data-flag-key='{Flow}'] .adminkit-flags-source").TextContent);
        Assert.Empty(_store.Writes);

        // The next save uses the version that the reload showed.
        Save(page);
        Assert.Equal(4, Assert.Single(_store.Writes).Versions[Flow]);
    }

    [Fact]
    public void After_a_conflict_the_state_line_shows_the_other_admins_value()
    {
        Declare(f => f.AddFlag(Flow));
        _lower = new Dictionary<string, string?> { [Flow] = "false" };
        var page = RenderPage();
        Row(page, Flow, "edit");
        Assert.Contains("Applies now: Off (Configuration)", page.Find(".adminkit-flags-panel-state").TextContent, StringComparison.Ordinal);
        Type(page, "Launch");
        _store.Add(TestFlags.Row(Flow, "true", version: 4));

        Save(page);

        Assert.Contains("Applies now: On (Override)", page.Find(".adminkit-flags-panel-state").TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll(".adminkit-flags-panel-notice"));
    }

    [Fact]
    public void A_write_that_loses_the_race_shows_the_conflict_and_the_panel_stays()
    {
        Declare(f => f.AddFlag(Flow));
        var page = RenderPage();
        Row(page, Flow, "edit");
        Type(page, "Launch");
        _store.ConflictNext = true;

        Save(page);

        Assert.Contains("Another admin changed", page.Find(".adminkit-flags-panel-notice").TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll(".adminkit-flags-panel"));
        Assert.False(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
    }

    [Fact]
    public void A_database_error_shows_a_general_text_and_no_value()
    {
        Declare(f => f.AddFlag(Flow));
        var page = RenderPage();
        Row(page, Flow, "edit");
        Type(page, "Launch");
        _store.FailNext = new InvalidOperationException("secret detail");

        Save(page);

        var notice = page.Find(".adminkit-flags-panel-notice").TextContent;
        Assert.Equal("The change could not be saved. Try again.", notice);
        Assert.DoesNotContain("secret detail", page.Markup, StringComparison.Ordinal);
    }

    // FF10: the permission is checked again at action time.
    [Fact]
    public void A_permission_that_is_gone_at_save_time_shows_the_forbidden_text()
    {
        Declare(f => f.AddFlag(Flow));
        var page = RenderPage();
        Row(page, Flow, "edit");
        Type(page, "Launch");
        _access.Manage = false;

        Save(page);

        Assert.Empty(page.FindAll(".adminkit-flags-panel"));
        Assert.Contains("do not have the permission", page.Find(".adminkit-flags-error").TextContent, StringComparison.Ordinal);
        Assert.Empty(_store.Writes);
    }

    [Fact]
    public void An_mfa_session_that_ended_at_save_time_shows_the_step_up_link()
    {
        Declare(f => f.AddFlag(Flow));
        var page = RenderPage();
        Row(page, Flow, "edit");
        Type(page, "Launch");
        _access.Mfa = false;

        Save(page);

        Assert.Single(page.FindAll(".adminkit-flags-step-up a"));
        Assert.Empty(_store.Writes);
    }

    [Fact]
    public void Descriptions_and_groups_are_resource_keys_when_the_host_uses_strings()
    {
        Declare(f => f.UseStrings<PageHostStrings>().AddFlag(Flow, d => { d.Description = "FlowDescription"; d.Group = "CheckoutGroup"; }).AddFlag(Suggestions, d => d.Description = "A plain text"));
        Services.AddSingleton<IStringLocalizerFactory>(new FakeLocalizerFactory(new Dictionary<string, string> { ["FlowDescription"] = "Neue Kasse", ["CheckoutGroup"] = "Kasse" }));

        var page = RenderPage();

        Assert.Equal("Neue Kasse", page.Find($"[data-flag-key='{Flow}'] .adminkit-flags-description").TextContent);
        Assert.Equal("A plain text", page.Find($"[data-flag-key='{Suggestions}'] .adminkit-flags-description").TextContent);
        Assert.Equal(["Kasse", "Other"], page.FindAll(".adminkit-flags-group").Select(g => g.TextContent));
    }

    [Fact]
    public void A_description_is_encoded_not_rendered_as_markup()
    {
        Declare(f => f.AddFlag(Flow, d => d.Description = "<script>alert(1)</script>"));

        var page = RenderPage();

        Assert.Empty(page.FindAll(".adminkit-flags-description script"));
        Assert.Equal("<script>alert(1)</script>", page.Find(".adminkit-flags-description").TextContent);
    }

    [Fact]
    public void A_list_that_cannot_load_shows_the_retry()
    {
        Declare(f => f.AddFlag(Flow));
        var settings = _flags.Build(readerMode: false);
        Services.AddSingleton(settings);
        Services.AddSingleton<IAdminAuthorization>(_access);
        _access.ViewFails = true;
        RegisterParts(settings);

        var page = Render<FlagsPage>();

        Assert.Single(page.FindAll(".adminkit-flags-load-failed"));
    }

    private sealed class PageHostStrings;

    private sealed class FakeLocalizerFactory(Dictionary<string, string> texts) : IStringLocalizerFactory
    {
        private readonly ResourceManagerStringLocalizerFactory _inner = new(Microsoft.Extensions.Options.Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance);

        // Only the host's own marker type gets the fake texts; the module strings stay real.
        public IStringLocalizer Create(Type resourceSource) => resourceSource == typeof(PageHostStrings) ? new Localizer(texts) : _inner.Create(resourceSource);

        public IStringLocalizer Create(string baseName, string location) => _inner.Create(baseName, location);

        private sealed class Localizer(Dictionary<string, string> texts) : IStringLocalizer
        {
            public LocalizedString this[string name] => texts.TryGetValue(name, out var value) ? new(name, value) : new(name, name, resourceNotFound: true);

            public LocalizedString this[string name, params object[] arguments] => this[name];

            public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => texts.Select(p => new LocalizedString(p.Key, p.Value));
        }
    }

    private sealed class WarnRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.IsOn(Flow))
            {
                context.Warning(Flow, "Check the payment page.");
            }

            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public void The_page_has_no_mud_spacing_classes_and_no_plain_mud_button()
    {
        Declare(f => f.AddFlag(Flow).AddFlag(Suggestions));
        _store.Add(TestFlags.Row(Flow, "true"));
        _store.Add(TestFlags.Row("Old:Flag", "true"));
        var page = RenderPage();
        Row(page, Flow, "edit");

        // Classes on the elements that the page writes (they have an adminkit- class), not on MudBlazor's own markup.
        var offenders = page.FindAll("[class]")
            .Where(e => e.ClassList.Any(c => c.StartsWith("adminkit-", StringComparison.Ordinal)))
            .SelectMany(e => e.ClassList)
            .Where(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^(m|p)[atrblxy]?-\d$|^(d-(none|flex|sm-flex)|align-center|flex-wrap)$"))
            .Distinct();
        Assert.Empty(offenders);
        Assert.Empty(page.FindAll("button.mud-button-root:not(.mud-icon-button):not(.adminkit-button)"));
        Assert.Empty(page.FindAll(".mud-paper-outlined"));
    }

    [Fact]
    public void A_disabled_save_says_what_is_missing()
    {
        Declare(f => f.AddFlag(Flow));
        var page = RenderPage();
        Row(page, Flow, "edit");

        Assert.Equal("Enter a reason to save.", page.Find(".adminkit-form-actions-reason").TextContent.Trim());
        Assert.True(page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled"));
        Type(page, "Because");
        Assert.Empty(page.FindAll(".adminkit-form-actions-reason"));
    }
}
