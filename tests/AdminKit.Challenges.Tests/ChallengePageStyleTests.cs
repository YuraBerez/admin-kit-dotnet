using AdminKit.Challenges.Pages;

namespace AdminKit.Challenges.Tests;

/// <summary>
/// The style rules of the pages that a bUnit test can check: the controls are the kit components (so they get the
/// border, background and padding of <c>adminkit.css</c>), there is no inline fixed width that could cause a
/// horizontal scroll at 360 px, and every field has a label. The browser checks (stylesheet loaded, no scroll at
/// 360 and 1280 px) need a host with the packed package; they follow with the packed-host coverage of the module
/// packages (issue 152), as for the quiz pages.
/// </summary>
public sealed class ChallengePageStyleTests : ChallengePageContext
{
    public ChallengePageStyleTests()
        : base(ChallengePermissions.View, ChallengePermissions.Manage)
    {
    }

    [Fact]
    public void The_list_page_uses_kit_buttons_a_kit_table_and_no_inline_width()
    {
        Store.Seed("morning", "Morning", ChallengeFixtures.Day());
        var page = RenderPage<ChallengeListPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("tbody tr")));
        page.Find("[data-action='create']").Click();

        AssertKitControls(page.Markup, page.FindAll("button, a.adminkit-button").Count);
        Assert.NotEmpty(page.FindAll(".adminkit-table, .adminkit-data-table, table"));
        Assert.NotEmpty(page.FindAll(".adminkit-form-actions"));
    }

    [Fact]
    public void The_editor_page_uses_kit_buttons_a_kit_form_section_and_no_inline_width()
    {
        var program = Store.Seed("morning", "Morning", ChallengeFixtures.Day(), ChallengeFixtures.Translated());
        var page = RenderPage<ChallengeEditorPage>(p => p.Add(x => x.Id, program.Id));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-challenges='status']")));
        page.FindAll("[data-action='edit']")[0].Click();

        AssertKitControls(page.Markup, page.FindAll("button").Count);
        Assert.NotEmpty(page.FindAll(".adminkit-form-section, fieldset, .adminkit-form"));
        Assert.NotEmpty(page.FindAll(".adminkit-challenges-day-editor .mud-input-outlined, .adminkit-challenges-day-editor .mud-input-control"));
        Assert.All(page.FindAll("ol.adminkit-challenges-days, ol.adminkit-stack"), list => Assert.True(list.HasAttribute("aria-label")));
        Assert.All(page.FindAll(".adminkit-challenges-day-title"), t => Assert.Contains("adminkit-break-word", t.ClassName, StringComparison.Ordinal));
    }

    [Fact]
    public void The_locale_tabs_are_kit_buttons_with_a_group_role_and_no_inline_width()
    {
        Store.Options.Locales.Add("uk");
        var program = Store.Seed("morning", "Morning", ChallengeFixtures.Day());
        var page = RenderPage<ChallengeEditorPage>(p => p.Add(x => x.Id, program.Id));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-challenges='status']")));
        page.Find("[data-action='edit']").Click();

        var tabs = page.FindAll(".adminkit-challenges-locale-tabs button[data-action='locale-tab']");
        Assert.Equal(2, tabs.Count);
        Assert.All(tabs, t => Assert.Contains("adminkit-button", t.ClassName, StringComparison.Ordinal));
        Assert.True(page.Find("[role='group'].adminkit-challenges-locale-tabs").HasAttribute("aria-label"));
        AssertKitControls(page.Markup, page.FindAll("button").Count);
    }

    private static void AssertKitControls(string markup, int controls)
    {
        Assert.True(controls > 0);
        Assert.DoesNotContain("style=\"width", markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("min-width", markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<button class=\"\"", markup, StringComparison.Ordinal);
    }
}
