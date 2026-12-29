using AdminKit.Challenges.Pages;
using AngleSharp.Dom;

namespace AdminKit.Challenges.Tests;

public sealed class ChallengeEditorPageTests : ChallengePageContext
{
    private ChallengeSummary _program = null!;

    public ChallengeEditorPageTests()
        : base(ChallengePermissions.View, ChallengePermissions.Manage)
    {
    }

    private IRenderedComponent<ChallengeEditorPage> Open(params ChallengeDay[] days)
    {
        _program = Store.Seed("morning", "Morning", days);
        var page = RenderPage<ChallengeEditorPage>(p => p.Add(x => x.Id, _program.Id));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-challenges='status']")));
        return page;
    }

    private static IElement Action(IRenderedComponent<ChallengeEditorPage> page, string action) => page.Find($"[data-action='{action}']");

    private static void Type(IRenderedComponent<ChallengeEditorPage> page, string cssClass, string value) => page.Find($".{cssClass} input, .{cssClass} textarea").Input(value);

    private static void Save(IRenderedComponent<ChallengeEditorPage> page) => page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

    private IReadOnlyList<ChallengeDay> Saved() => Store.GetDraftAsync(_program.Id, default).GetAwaiter().GetResult()!.Days;

    private static void AddDay(IRenderedComponent<ChallengeEditorPage> page, string lesson, string action, string cheer, string? art = null)
    {
        Action(page, "add-day").Click();
        Type(page, "adminkit-challenges-lesson", lesson);
        Type(page, "adminkit-challenges-micro-action", action);
        Type(page, "adminkit-challenges-cheer", cheer);
        if (art is not null)
        {
            Type(page, "adminkit-challenges-art-key", art);
        }

        Action(page, "day-apply").Click();
    }

    [Fact]
    public void The_editor_lists_the_days_in_order_and_shows_the_status_in_kit_components()
    {
        var page = Open(ChallengeFixtures.Day(action: "First"), ChallengeFixtures.Day(action: "Second", art: "sunrise"));

        var rows = page.FindAll(".adminkit-challenges-day-title").Select(t => t.TextContent.Replace("\n", " ").Trim()).ToList();
        Assert.Equal(["Day 1. First", "Day 2. Second"], rows);
        Assert.Contains("sunrise", page.Find(".adminkit-challenges-day-art").TextContent, StringComparison.Ordinal);
        Assert.Contains("never published", page.Find("[data-challenges='status']").TextContent, StringComparison.Ordinal);
        Assert.Contains("Default locale: en", page.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(page.FindAll(".adminkit-button-primary"));
        Assert.NotEmpty(page.FindAll(".adminkit-form-actions"));
    }

    [Fact]
    public void A_missing_program_shows_the_empty_state()
    {
        var page = RenderPage<ChallengeEditorPage>(p => p.Add(x => x.Id, Guid.NewGuid()));

        page.WaitForAssertion(() => Assert.Contains("does not exist", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void Adding_a_day_and_saving_stores_it_and_the_save_button_is_blocked_before_a_change()
    {
        var page = Open();
        Assert.Contains("no changes to save", page.Markup, StringComparison.Ordinal);

        AddDay(page, "A lesson", "Walk", "Nice", "walk-art");
        Save(page);

        page.WaitForAssertion(() => Assert.Single(Saved()));
        Assert.Equal(("A lesson", "Walk", "Nice", "walk-art"), (Saved()[0].Lesson["en"], Saved()[0].MicroAction["en"], Saved()[0].Cheer["en"], Saved()[0].ArtKey));
        Assert.Contains("Draft saved.", page.Find("[data-challenges='live']").TextContent, StringComparison.Ordinal);
        Assert.Contains("save:admin-1", Store.Actors);
    }

    [Fact]
    public void An_invalid_day_is_refused_with_text_and_stays_in_the_editor()
    {
        var page = Open();

        Action(page, "add-day").Click();
        Action(page, "day-apply").Click();

        Assert.Contains("needs a text in the default locale", page.Find(".adminkit-challenges-day-problems").TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(page.FindAll(".adminkit-challenges-day-editor"));
        Type(page, "adminkit-challenges-lesson", "L");
        Type(page, "adminkit-challenges-micro-action", "A");
        Type(page, "adminkit-challenges-cheer", "C");
        Type(page, "adminkit-challenges-art-key", "Bad Art");
        Action(page, "day-apply").Click();
        Assert.Contains("art key", page.Find(".adminkit-challenges-day-problems").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Editing_a_day_changes_the_default_locale_and_keeps_the_translations()
    {
        var page = Open(ChallengeFixtures.Translated());

        Action(page, "edit").Click();
        Type(page, "adminkit-challenges-micro-action", "Run");
        Action(page, "day-apply").Click();
        Save(page);

        page.WaitForAssertion(() => Assert.Equal("Run", Saved()[0].MicroAction["en"]));
        Assert.Equal("Зроби це", Saved()[0].MicroAction["uk"]);
        Assert.Equal("Урок", Saved()[0].Lesson["uk"]);
        Assert.Equal("sunrise", Saved()[0].ArtKey);
    }

    [Fact]
    public void A_cancelled_edit_leaves_the_draft_as_it_was()
    {
        var page = Open(ChallengeFixtures.Day(action: "Keep"));

        Action(page, "edit").Click();
        Type(page, "adminkit-challenges-micro-action", "Changed");
        Action(page, "day-cancel").Click();

        Assert.Contains("Keep", page.Find(".adminkit-challenges-day-title").TextContent, StringComparison.Ordinal);
        Assert.Contains("no changes to save", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Days_move_and_the_numbers_follow()
    {
        var page = Open(ChallengeFixtures.Day(action: "One"), ChallengeFixtures.Day(action: "Two"));

        page.FindAll("[data-action='down']")[0].Click();
        Save(page);

        page.WaitForAssertion(() => Assert.Equal(["Two", "One"], Saved().Select(d => d.MicroAction["en"])));
        Assert.True(page.FindAll("[data-action='up']")[0].HasAttribute("disabled"));
    }

    [Fact]
    public void Deleting_a_day_asks_first_and_cancel_keeps_it()
    {
        var page = Open(ChallengeFixtures.Day(action: "One"), ChallengeFixtures.Day(action: "Two"));

        page.FindAll("[data-action='delete']")[0].Click();
        Answer(confirm: false);
        Assert.Equal(2, page.FindAll(".adminkit-challenges-day").Count);

        page.FindAll("[data-action='delete']")[0].Click();
        Answer(confirm: true);
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".adminkit-challenges-day")));
        Save(page);
        page.WaitForAssertion(() => Assert.Equal(["Two"], Saved().Select(d => d.MicroAction["en"])));
    }

    [Fact]
    public void Publish_needs_a_saved_draft_with_a_day_then_makes_a_version_and_unpublish_stops_it()
    {
        var page = Open();
        Assert.True(Action(page, "publish").HasAttribute("disabled"));
        Assert.Contains("Add at least one day", page.Find("[data-challenges='publish-reason']").TextContent, StringComparison.Ordinal);

        AddDay(page, "L", "A", "C");
        Assert.Contains("Save the draft first", page.Find("[data-challenges='publish-reason']").TextContent, StringComparison.Ordinal);
        Save(page);
        page.WaitForAssertion(() => Assert.False(Action(page, "publish").HasAttribute("disabled")));
        Action(page, "publish").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("version 1 is live", page.Find("[data-challenges='status']").TextContent, StringComparison.Ordinal));
        Assert.Single(Store.Snapshots);
        Action(page, "unpublish").Click();
        Answer(confirm: true);
        page.WaitForAssertion(() => Assert.Contains("no longer served", page.Find("[data-challenges='status']").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void A_change_that_another_admin_made_first_is_shown_with_a_reload_button()
    {
        var page = Open(ChallengeFixtures.Day());
        AddDay(page, "L", "A", "C");
        Store.ChangeUnderneath = true;

        Save(page);

        page.WaitForAssertion(() => Assert.Contains("changed", page.Find("[data-challenges='error']").TextContent, StringComparison.Ordinal));
        Assert.NotEmpty(page.FindAll("[data-action='reload']"));
    }

    [Fact]
    public void A_store_failure_is_text_on_the_page_and_the_draft_in_memory_stays()
    {
        var page = Open();
        AddDay(page, "L", "A", "C");
        Store.FailNext = new InvalidOperationException("database down");

        Save(page);

        page.WaitForAssertion(() => Assert.Contains("could not be completed", page.Find("[data-challenges='error']").TextContent, StringComparison.Ordinal));
        Assert.Single(page.FindAll(".adminkit-challenges-day"));
    }

    [Fact]
    public void A_load_failure_shows_the_error_state()
    {
        _program = Store.Seed("morning", "Morning");
        Store.FailNext = new InvalidOperationException("database down");

        var page = RenderPage<ChallengeEditorPage>(p => p.Add(x => x.Id, _program.Id));

        page.WaitForAssertion(() => Assert.Contains("Could not load the program", page.Markup, StringComparison.Ordinal));
    }

    private IRenderedComponent<ChallengeEditorPage> OpenWithLocales(params ChallengeDay[] days)
    {
        Store.Options.Locales.Add("uk");
        Store.Options.Locales.Add("pt-br");
        return Open(days);
    }

    private static string Tab(IRenderedComponent<ChallengeEditorPage> page, string locale) => page.Find($"[data-action='locale-tab'][data-locale='{locale}']").GetAttribute("data-fallback")!;

    [Fact]
    public void Without_configured_locales_the_editor_has_no_tabs()
    {
        var page = Open(ChallengeFixtures.Day());
        Action(page, "edit").Click();

        Assert.Empty(page.FindAll("[data-action='locale-tab']"));
    }

    [Fact]
    public void The_tabs_follow_the_configured_locales_and_mark_the_fallback_state()
    {
        var page = OpenWithLocales(ChallengeFixtures.Translated());
        Action(page, "edit").Click();

        Assert.Equal(["en", "uk", "pt-BR"], page.FindAll("[data-action='locale-tab']").Select(t => t.GetAttribute("data-locale")!).ToList());
        Assert.Equal("true", page.Find("[data-locale='en']").GetAttribute("aria-pressed"));
        Assert.Equal(("none", "none", "all"), (Tab(page, "en"), Tab(page, "uk"), Tab(page, "pt-BR")));
        Assert.Contains("uses en", page.Find("[data-locale='pt-BR']").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_locale_shows_the_default_text_as_the_fallback_and_a_note()
    {
        var page = OpenWithLocales(ChallengeFixtures.Translated());
        Action(page, "edit").Click();
        page.Find("[data-locale='pt-BR']").Click();

        Assert.Equal("true", page.Find("[data-locale='pt-BR']").GetAttribute("aria-pressed"));
        Assert.Equal("en: Lesson", page.Find(".adminkit-challenges-lesson textarea").GetAttribute("placeholder"));
        Assert.Contains("the en text is published for: lesson, micro action, cheer", page.Find("[data-challenges='fallback-note']").TextContent, StringComparison.Ordinal);
        Assert.Contains("pt-BR", page.Find(".adminkit-challenges-lesson").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Typing_in_a_tab_updates_its_fallback_state_and_keeps_the_other_locales_when_saved()
    {
        var page = OpenWithLocales(ChallengeFixtures.Translated());
        Action(page, "edit").Click();
        page.Find("[data-locale='pt-BR']").Click();
        Type(page, "adminkit-challenges-lesson", "Lição");
        Type(page, "adminkit-challenges-micro-action", "Faça");
        Type(page, "adminkit-challenges-cheer", "Parabéns");

        Assert.Equal("none", Tab(page, "pt-BR"));
        page.Find("[data-locale='en']").Click();
        Type(page, "adminkit-challenges-lesson", "Changed");
        Action(page, "day-apply").Click();
        Save(page);

        page.WaitForAssertion(() => Assert.Equal("Changed", Saved()[0].Lesson["en"]));
        Assert.Equal(("Урок", "Lição"), (Saved()[0].Lesson["uk"], Saved()[0].Lesson["pt-BR"]));
        Assert.Equal("Parabéns", Saved()[0].Cheer["pt-BR"]);
    }

    [Fact]
    public void A_day_without_the_default_text_is_refused_even_when_another_locale_has_text()
    {
        var page = OpenWithLocales(ChallengeFixtures.Translated());
        Action(page, "edit").Click();
        Type(page, "adminkit-challenges-lesson", " ");
        Action(page, "day-apply").Click();

        Assert.Contains("default locale 'en'", page.Find(".adminkit-challenges-day-problems").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Publish_fills_each_configured_locale_that_is_empty_with_the_default_text()
    {
        var page = OpenWithLocales(ChallengeFixtures.Translated());
        Action(page, "publish").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Single(Store.Snapshots));
        var day = Store.Snapshots[0].Snapshot.Days[0];
        Assert.Equal(("Урок", "Lesson"), (day.Lesson["uk"], day.Lesson["pt-BR"]));
        Assert.Equal("Well done", day.Cheer["pt-BR"]);
        Assert.Equal("Молодець", day.Cheer["uk"]);
    }
}

public sealed class ChallengeEditorViewerTests : ChallengePageContext
{
    public ChallengeEditorViewerTests()
        : base(ChallengePermissions.View)
    {
    }

    [Fact]
    public void A_viewer_sees_the_days_but_no_controls()
    {
        var program = Store.Seed("morning", "Morning", ChallengeFixtures.Day());

        var page = RenderPage<ChallengeEditorPage>(p => p.Add(x => x.Id, program.Id));

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".adminkit-challenges-day")));
        Assert.Empty(page.FindAll("[data-action='add-day']"));
        Assert.Empty(page.FindAll("[data-action='edit']"));
        Assert.Empty(page.FindAll("[data-action='publish']"));
        Assert.True(page.Find(".adminkit-challenges-title-field input").HasAttribute("readonly"));
    }
}
