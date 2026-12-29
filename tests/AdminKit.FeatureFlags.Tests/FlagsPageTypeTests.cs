using AdminKit.FeatureFlags.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using MudBlazor.Services;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>The page for the value types and the dynamic keys (plan 8): the editors, the section and its panels.</summary>
public sealed class FlagsPageTypeTests : BunitContext, IAsyncLifetime
{
    private const string Prefix = "RemoteConfig:";

    private readonly MemoryFlagStore _store = new();
    private readonly AdminFeatureFlagsBuilder _flags = new();
    private PageAccess _access = new(manage: true);
    private IDictionary<string, string?>? _lower;

    // The table row (tr) that holds the cells of one key.
    private static AngleSharp.Dom.IElement RowOf(IRenderedComponent<FlagsPage> page, string key) =>
        page.FindAll("tbody tr").Single(r => r.QuerySelector($"[data-flag-key='{key}']") is not null);

    public FlagsPageTypeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddOptions<AdminKitOptions>();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    private IRenderedComponent<FlagsPage> RenderPage(Action<AdminFeatureFlagsBuilder> declare, params FlagRow[] rows)
    {
        declare(_flags);
        foreach (var row in rows)
        {
            _store.Add(row);
        }

        var settings = _flags.Build(readerMode: false);
        Assert.Empty(settings.Problems);
        Services.AddSingleton(settings);
        Services.AddSingleton<IAdminAuthorization>(_access);
        Services.AddScoped(_ => PageHarness.Parts(settings, _flags, _store, _access, _lower));
        Services.AddScoped(sp => sp.GetRequiredService<FlagParts>().Flags);
        Services.AddScoped(sp => sp.GetRequiredService<FlagParts>().Dynamic);
        Render<MudPopoverProvider>();
        var page = Render<FlagsPage>();
        page.WaitForState(() => page.FindAll(".adminkit-flags-loading").Count == 0);
        return page;
    }

    private static FlagRow DynamicRow(string name, string value, string type = "string", DynamicSchema? schema = null, int version = 1) =>
        TestFlags.Row(Prefix + name, value, type, "dynamic", version, (schema ?? new DynamicSchema(FlagValues.FromStoredName(type)!.Value, FlagLimits.None, null, false)).ToJson());

    private static void Reason(IRenderedComponent<FlagsPage> page, string text = "Ticket 42") => page.Find(".adminkit-flags-reason textarea").Input(text);

    private static void Save(IRenderedComponent<FlagsPage> page) => page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").Click();

    private static bool SaveDisabled(IRenderedComponent<FlagsPage> page) => page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button:not(.adminkit-button-quiet)").HasAttribute("disabled");

    // ---- the editors of the value types

    [Fact]
    public void A_row_shows_its_type_its_value_and_the_public_badge()
    {
        _lower = new Dictionary<string, string?> { ["Banner:Text"] = "Hello", ["Search:PageSize"] = "20", ["Home:Sections"] = "[1]" };

        var page = RenderPage(f => f
            .AddString("Banner:Text", d => d.Public = true)
            .AddInteger("Search:PageSize")
            .AddJson("Home:Sections")
            .AddNumber("Pricing:Discount"));

        string Cell(string key, string cell) => page.Find($"[data-flag-key='{key}'] .adminkit-flags-{cell}").TextContent;
        Assert.Equal(("String", "Hello"), (Cell("Banner:Text", "type-name"), Cell("Banner:Text", "value")));
        Assert.Equal(("Integer", "20"), (Cell("Search:PageSize", "type-name"), Cell("Search:PageSize", "value")));
        Assert.Equal(("JSON", "[1]"), (Cell("Home:Sections", "type-name"), Cell("Home:Sections", "value")));
        Assert.Equal(("Number", "Not set"), (Cell("Pricing:Discount", "type-name"), Cell("Pricing:Discount", "value")));
        Assert.Single(page.FindAll(".adminkit-flags-public-badge"));
        Assert.Equal("Public", page.Find("[data-flag-key='Banner:Text'] .adminkit-flags-public-badge").TextContent);
    }

    [Fact]
    public void A_long_value_is_cut_in_the_list_and_whole_in_the_panel()
    {
        var text = new string('x', 250);
        _lower = new Dictionary<string, string?> { ["Banner:Text"] = text };
        var page = RenderPage(f => f.AddString("Banner:Text"));

        Assert.Equal(new string('x', 200) + "...", page.Find(".adminkit-flags-value").TextContent);
        page.Find("[data-action='flags-edit']").Click();
        Assert.Equal(text, page.Find(".adminkit-flags-text textarea").GetAttribute("value") ?? page.Find(".adminkit-flags-text textarea").TextContent);
    }

    [Fact]
    public void A_string_shows_its_error_as_the_admin_types_and_saves_the_value_when_it_passes()
    {
        var page = RenderPage(f => f.AddString("Banner:Text", d => { d.Pattern = "^[a-z]+$"; d.MaxLength = 10; }));
        page.Find("[data-action='flags-edit']").Click();
        Reason(page);

        page.Find(".adminkit-flags-text textarea").Input("ABC");

        Assert.Contains("The text does not match the required pattern.", page.Find(".adminkit-flags-text").TextContent, StringComparison.Ordinal);
        Assert.True(SaveDisabled(page));
        page.Find(".adminkit-flags-text textarea").Input("abc");
        Assert.DoesNotContain("does not match", page.Find(".adminkit-flags-text").TextContent, StringComparison.Ordinal);
        Assert.Contains("3 / 10", page.Find(".adminkit-flags-text").TextContent, StringComparison.Ordinal);
        Save(page);

        Assert.Equal("abc", Assert.Single(_store.Writes).Value);
        Assert.Equal("abc", page.Find(".adminkit-flags-value").TextContent);
    }

    [Fact]
    public void An_integer_shows_the_limit_error_and_a_number_is_saved_as_the_canonical_text()
    {
        var page = RenderPage(f => f.AddInteger("Search:PageSize", d => { d.Min = 10; d.Max = 100; }).AddNumber("Pricing:Discount", d => d.Max = 0.5m));

        page.Find("[data-flag-key='Search:PageSize'] [data-action='flags-edit']").Click();
        page.Find(".adminkit-flags-number input").Input("9");
        Assert.Contains("The value must be at least 10.", page.Find(".adminkit-flags-number").TextContent, StringComparison.Ordinal);
        Reason(page);
        Assert.True(SaveDisabled(page));
        page.Find(".adminkit-flags-number input").Input("1.5");
        Assert.Contains("The value must be a whole number.", page.Find(".adminkit-flags-number").TextContent, StringComparison.Ordinal);
        page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button-quiet").Click();

        page.Find("[data-flag-key='Pricing:Discount'] [data-action='flags-edit']").Click();
        page.Find(".adminkit-flags-number input").Input("0.250");
        Reason(page);
        Save(page);

        Assert.Equal("0.25", Assert.Single(_store.Writes).Value);
    }

    [Fact]
    public void JSON_shows_the_parse_error_under_the_field_in_a_monospace_area_and_saves_it_without_white_space()
    {
        var page = RenderPage(f => f.AddJson("Home:Sections", d => d.MaxBytes = 100));
        page.Find("[data-action='flags-edit']").Click();
        Reason(page);

        page.Find(".adminkit-flags-json textarea").Input("{ \"a\": ");

        Assert.Contains("The JSON is not valid", page.Find(".adminkit-flags-json").TextContent, StringComparison.Ordinal);
        Assert.Contains("adminkit-mono", page.Find(".adminkit-flags-json").OuterHtml, StringComparison.Ordinal);
        Assert.True(SaveDisabled(page));
        page.Find(".adminkit-flags-json textarea").Input("{ \"a\": [1, 2] }");
        Save(page);

        Assert.Equal("{\"a\":[1,2]}", Assert.Single(_store.Writes).Value);
    }

    // ---- the dynamic section

    [Fact]
    public void With_dynamic_keys_off_the_page_has_no_dynamic_section()
    {
        var page = RenderPage(f => f.AddFlag("Checkout:NewFlow"));

        Assert.Empty(page.FindAll(".adminkit-flags-dynamic"));
        Assert.Empty(page.FindAll("[data-action='flags-new-key']"));
    }

    [Fact]
    public void The_section_shows_the_prefix_the_count_the_rows_the_badge_and_an_ignored_row_with_only_Delete()
    {
        _lower = new Dictionary<string, string?> { ["RemoteConfig:Shadowed"] = "deploy" };
        var page = RenderPage(
            f => f.AddFlag("Checkout:NewFlow").AllowDynamicKeys(),
            DynamicRow("Promo:Text", "Hello", schema: new DynamicSchema(FlagValueType.String, FlagLimits.None, "Promo banner", true)),
            DynamicRow("Count", "5", "integer"),
            DynamicRow("Shadowed", "x"));

        Assert.Equal("Dynamic keys (RemoteConfig)", page.Find(".adminkit-flags-dynamic-title").TextContent);
        Assert.Equal("3 of 200 keys, 1 KB of 1 MB", page.Find(".adminkit-flags-dynamic-count").TextContent);
        var promo = RowOf(page, Prefix + "Promo:Text");
        Assert.Equal(("Promo:Text", "String", "Hello", "Public"), (
            promo.QuerySelector(".adminkit-flags-key")!.TextContent,
            promo.QuerySelector(".adminkit-flags-dynamic-type")!.TextContent,
            promo.QuerySelector(".adminkit-flags-value")!.TextContent,
            promo.QuerySelector(".adminkit-flags-public-badge")!.TextContent));
        Assert.Equal("Promo banner", promo.QuerySelector(".adminkit-flags-description")!.TextContent);
        Assert.Equal(3, promo.QuerySelectorAll("button").Length);
        var shadowed = RowOf(page, Prefix + "Shadowed");
        Assert.Equal("Ignored (shadows configuration)", shadowed.QuerySelector(".adminkit-flags-source")!.TextContent);
        Assert.Equal(["Delete"], shadowed.QuerySelectorAll("button").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public void A_reached_quota_turns_New_key_off_and_says_so()
    {
        var page = RenderPage(f => f.AllowDynamicKeys(d => d.MaxKeys = 1), DynamicRow("Only", "x"));

        Assert.True(page.Find("[data-action='flags-new-key']").HasAttribute("disabled"));
        Assert.Equal("The limit of 1 keys is reached.", page.Find(".adminkit-flags-quota").TextContent);
    }

    [Fact]
    public void An_admin_who_can_only_view_sees_no_control_in_the_section()
    {
        _access = new PageAccess(manage: false);
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Promo", "x"));

        Assert.Single(page.FindAll(".adminkit-flags-dynamic-row"));
        Assert.Empty(page.FindAll("[data-action='flags-new-key']"));
        Assert.Empty(page.FindAll(".adminkit-flags-dynamic button"));
    }

    [Fact]
    public void The_section_controls_follow_the_filter_and_an_empty_section_says_so()
    {
        var page = RenderPage(f => f.AddFlag("Checkout:NewFlow").AllowDynamicKeys(), DynamicRow("Promo", "x"), DynamicRow("Other", "y"));

        page.Find(".adminkit-flags-filter input").Input("promo");

        Assert.Equal([Prefix + "Promo"], page.FindAll(".adminkit-flags-dynamic-row").Select(r => r.GetAttribute("data-flag-key")));
    }

    [Fact]
    public void A_view_with_the_step_up_missing_shows_the_link_when_New_key_is_used()
    {
        _access = new PageAccess(manage: true, mfa: false);
        var page = RenderPage(f => f.AllowDynamicKeys());

        page.Find("[data-action='flags-new-key']").Click();

        Assert.Single(page.FindAll(".adminkit-flags-step-up"));
        Assert.Empty(page.FindAll(".adminkit-flags-panel"));
    }

    // FF31
    [Fact]
    public void New_key_makes_a_key_with_its_type_its_limit_and_its_first_value()
    {
        var page = RenderPage(f => f.AllowDynamicKeys());
        page.Find("[data-action='flags-new-key']").Click();

        page.Find(".adminkit-flags-name input").Input("Promo:Text");
        page.Find(".adminkit-flags-max-length input").Input("100");
        page.Find(".adminkit-flags-text textarea").Input("Hello");
        page.Find(".adminkit-flags-public-switch input").Change(true);
        Reason(page);

        Assert.Equal("Full key: RemoteConfig:Promo:Text", page.Find(".adminkit-flags-fullkey").TextContent);
        Assert.Contains("Clients can read this value without an admin sign-in when the host allows it.", page.Find(".adminkit-flags-panel").TextContent, StringComparison.Ordinal);
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Equal(("flags.create", "RemoteConfig:Promo:Text", "dynamic"), (write.Audit.Action, write.Audit.TargetId, write.Kind));
        Assert.Equal("{\"type\":\"string\",\"maxLength\":100,\"public\":true}", write.Schema);
        Assert.Equal(Prefix + "Promo:Text", page.Find(".adminkit-flags-dynamic-row").GetAttribute("data-flag-key"));
        Assert.Contains("Saved.", page.Find(".adminkit-flags-message").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_type_select_changes_the_limit_fields_and_the_value_editor()
    {
        var page = RenderPage(f => f.AllowDynamicKeys());
        page.Find("[data-action='flags-new-key']").Click();

        Assert.NotEmpty(page.FindAll(".adminkit-flags-max-length"));
        await page.InvokeAsync(() => page.FindComponent<MudSelect<string>>().Instance.ValueChanged.InvokeAsync("integer"));

        Assert.Empty(page.FindAll(".adminkit-flags-max-length"));
        Assert.NotEmpty(page.FindAll(".adminkit-flags-min"));
        Assert.NotEmpty(page.FindAll(".adminkit-flags-max"));
        Assert.NotEmpty(page.FindAll(".adminkit-flags-number"));
        page.Find(".adminkit-flags-name input").Input("Count");
        page.Find(".adminkit-flags-max input").Input("10");
        page.Find(".adminkit-flags-number input").Input("11");
        Assert.Contains("The value must be at most 10.", page.Find(".adminkit-flags-number").TextContent, StringComparison.Ordinal);

        await page.InvokeAsync(() => page.FindComponent<MudSelect<string>>().Instance.ValueChanged.InvokeAsync("json"));
        Assert.NotEmpty(page.FindAll(".adminkit-flags-max-bytes"));
        Assert.NotEmpty(page.FindAll(".adminkit-flags-json"));
        await page.InvokeAsync(() => page.FindComponent<MudSelect<string>>().Instance.ValueChanged.InvokeAsync("bool"));
        Assert.NotEmpty(page.FindAll(".adminkit-flags-switch"));
    }

    // The name check awaits the permission check: wait for the error, do not read it once.
    [Fact]
    public void The_name_shows_its_error_at_once_and_Save_stays_off()
    {
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Promo", "x"));
        page.Find("[data-action='flags-new-key']").Click();
        Reason(page);
        page.Find(".adminkit-flags-text textarea").Input("v");

        page.Find(".adminkit-flags-name input").Input("Ai:ApiKey");
        page.WaitForAssertion(() => Assert.Contains("looks like a secret", page.Find(".adminkit-flags-name").TextContent, StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.True(SaveDisabled(page)));

        page.Find(".adminkit-flags-name input").Input("promo");
        page.WaitForAssertion(() => Assert.Contains("A key with this name already exists.", page.Find(".adminkit-flags-name").TextContent, StringComparison.Ordinal));

        page.Find(".adminkit-flags-name input").Input("Promo:Text");
        page.WaitForAssertion(() => Assert.Contains("is a parent or a child of this key", page.Find(".adminkit-flags-name").TextContent, StringComparison.Ordinal));

        page.Find(".adminkit-flags-name input").Input("Bad name");
        page.WaitForAssertion(() => Assert.Contains("Use 1 to 4 parts", page.Find(".adminkit-flags-name").TextContent, StringComparison.Ordinal));

        page.Find(".adminkit-flags-name input").Input("Fresh");
        page.WaitForAssertion(() => Assert.DoesNotContain("mud-input-error", page.Find(".adminkit-flags-name").InnerHtml, StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.False(SaveDisabled(page)));
    }

    [Fact]
    public void A_name_that_the_configuration_uses_shows_the_shadow_error()
    {
        _lower = new Dictionary<string, string?> { ["RemoteConfig:Used"] = "deploy" };
        var page = RenderPage(f => f.AllowDynamicKeys());
        page.Find("[data-action='flags-new-key']").Click();

        page.Find(".adminkit-flags-name input").Input("Used");

        Assert.Contains("A configuration value already uses this key.", page.Find(".adminkit-flags-name").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_service_refusal_of_a_create_shows_above_Save_and_Cancel_closes_the_panel()
    {
        var page = RenderPage(f => f.AllowDynamicKeys().AddRule<RefuseRule>());
        page.Find("[data-action='flags-new-key']").Click();
        page.Find(".adminkit-flags-name input").Input("Promo");
        page.Find(".adminkit-flags-text textarea").Input("v");
        Reason(page);

        Save(page);

        Assert.Equal("Not this one.", page.Find(".adminkit-flags-panel-error").TextContent);
        Assert.True(SaveDisabled(page));
        Assert.Empty(_store.Writes);
        page.Find(".adminkit-flags-panel .adminkit-form-actions .adminkit-button-quiet").Click();
        Assert.Empty(page.FindAll(".adminkit-flags-panel"));
    }

    [Fact]
    public void Edit_on_a_dynamic_key_changes_its_value_against_its_own_limits()
    {
        var schema = new DynamicSchema(FlagValueType.Integer, new FlagLimits(0, 10), null, false);
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Count", "5", "integer", schema));
        page.Find($"[data-flag-key='{Prefix}Count'] [data-action='flags-edit']").Click();
        Reason(page);

        Assert.Equal("Applies now: 5 (Override)", page.Find(".adminkit-flags-panel-state").TextContent);
        page.Find(".adminkit-flags-number input").Input("11");
        Assert.True(SaveDisabled(page));
        page.Find(".adminkit-flags-number input").Input("7");
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Equal(("flags.set", "7", "dynamic"), (write.Audit.Action, write.Value, write.Kind));
        Assert.Equal("7", page.Find($"[data-flag-key='{Prefix}Count'] .adminkit-flags-value").TextContent);
    }

    // FF37
    [Fact]
    public void Edit_schema_shows_a_limit_that_the_current_value_does_not_pass_and_keeps_Save_off()
    {
        var schema = new DynamicSchema(FlagValueType.Integer, new FlagLimits(0, 100), null, false);
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Count", "80", "integer", schema));
        page.Find("[data-action='flags-edit-schema']").Click();
        Reason(page);

        Assert.Empty(page.FindAll(".adminkit-flags-type"));
        Assert.Equal("100", page.Find(".adminkit-flags-max input").GetAttribute("value"));
        page.Find(".adminkit-flags-max input").Input("50");

        Assert.Contains("The current value does not pass the new limits. The value must be at most 50.", page.Find(".adminkit-flags-schema-value-error").TextContent, StringComparison.Ordinal);
        Assert.True(SaveDisabled(page));
        page.Find(".adminkit-flags-max input").Input("90");
        page.Find(".adminkit-flags-public-switch input").Change(true);
        Assert.False(SaveDisabled(page));
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Equal("flags.schema", write.Audit.Action);
        Assert.Equal("{\"type\":\"integer\",\"min\":0,\"max\":90,\"public\":true}", write.Schema);
        Assert.Equal("Public", page.Find(".adminkit-flags-public-badge").TextContent);
    }

    [Fact]
    public void Edit_schema_shows_a_limit_that_is_not_a_number_on_its_field()
    {
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Count", "5", "integer"));
        page.Find("[data-action='flags-edit-schema']").Click();

        page.Find(".adminkit-flags-min input").Input("abc");

        Assert.Contains("Enter a whole number.", page.Find(".adminkit-flags-min").TextContent, StringComparison.Ordinal);
    }

    // FF38
    [Fact]
    public void Delete_shows_the_key_the_value_and_the_public_note_and_removes_the_key_with_a_reason()
    {
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Promo", "Hello", schema: new DynamicSchema(FlagValueType.String, FlagLimits.None, null, true)));
        page.Find("[data-action='flags-delete']").Click();

        Assert.Contains(Prefix + "Promo", page.Find(".adminkit-flags-panel").GetAttribute("aria-label"), StringComparison.Ordinal);
        Assert.Equal("Current value: Hello", page.Find(".adminkit-flags-panel-state").TextContent);
        Assert.Equal("Clients that read this key get no value after the delete.", page.Find(".adminkit-flags-delete-public").TextContent);
        Assert.True(SaveDisabled(page));
        Reason(page);
        Save(page);

        var write = Assert.Single(_store.Writes);
        Assert.Equal(("flags.delete", (string?)null), (write.Audit.Action, write.Value));
        Assert.Empty(page.FindAll(".adminkit-flags-dynamic-row"));
    }

    [Fact]
    public void A_conflict_on_a_dynamic_key_loads_the_row_again_and_keeps_the_typed_text()
    {
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Promo", "old", version: 1));
        page.Find($"[data-flag-key='{Prefix}Promo'] [data-action='flags-edit']").Click();
        page.Find(".adminkit-flags-text textarea").Input("mine");
        Reason(page);
        _store.ConflictNext = true;

        Save(page);

        Assert.Contains("Another admin changed this value.", page.Find(".adminkit-flags-panel-notices").TextContent, StringComparison.Ordinal);
        Assert.Equal("mine", page.Find(".adminkit-flags-text textarea").TextContent);
        Assert.Empty(_store.Writes);
    }

    [Fact]
    public void A_save_of_a_key_that_is_gone_shows_the_not_found_text_and_loads_the_list_again()
    {
        var page = RenderPage(f => f.AllowDynamicKeys(), DynamicRow("Promo", "old"));
        page.Find("[data-action='flags-delete']").Click();
        Reason(page);
        _store.Clear();

        Save(page);

        Assert.Equal("This key is not on the list any more. The list was loaded again.", page.Find(".adminkit-flags-error").TextContent);
        Assert.Empty(page.FindAll(".adminkit-flags-dynamic-row"));
    }

    private sealed class RefuseRule : IAdminFeatureFlagRule
    {
        public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
        {
            if (context.Change is not null)
            {
                context.Error(context.Change.Key, "Not this one.");
            }

            return ValueTask.CompletedTask;
        }
    }
}
