using AdminKit.Challenges.Pages;

namespace AdminKit.Challenges.Tests;

public sealed class DayFormTests
{
    [Fact]
    public void A_new_form_is_empty_and_gives_a_day_that_the_validator_refuses()
    {
        var day = DayForm.New("en").ToDay();

        Assert.Empty(day.Lesson);
        Assert.Null(day.ArtKey);
        Assert.Equal(3, ChallengeValidator.ValidateDays([day], "en").Count);
    }

    [Fact]
    public void Editing_the_default_locale_keeps_the_other_locales()
    {
        var form = DayForm.From(ChallengeFixtures.Translated(), "en");

        form.Lesson = "  New lesson ";
        form.ArtKey = "  ";
        var day = form.ToDay();

        Assert.Equal(("New lesson", "Урок"), (day.Lesson["en"], day.Lesson["uk"]));
        Assert.Equal("Зроби це", day.MicroAction["uk"]);
        Assert.Null(day.ArtKey);
    }

    [Fact]
    public void A_form_copies_the_day_so_a_cancelled_edit_changes_nothing()
    {
        var original = ChallengeFixtures.Translated();
        var form = DayForm.From(original, "en");

        form.Cheer = "Changed";

        Assert.Equal("Well done", original.Cheer["en"]);
        Assert.Equal("sunrise", form.ToDay().ArtKey);
    }

    [Fact]
    public void Clearing_a_text_removes_only_the_default_locale()
    {
        var form = DayForm.From(ChallengeFixtures.Translated(), "en");

        form.Lesson = string.Empty;
        var day = form.ToDay();

        Assert.False(day.Lesson.ContainsKey("en"));
        Assert.True(day.Lesson.ContainsKey("uk"));
    }

    [Fact]
    public void A_form_of_a_day_without_the_default_locale_starts_with_an_empty_field() =>
        Assert.Equal(string.Empty, DayForm.From(new ChallengeDay(new Dictionary<string, string> { ["uk"] = "У" }, ChallengeFixtures.Text("a"), ChallengeFixtures.Text("c")), "en").Lesson);

    [Fact]
    public void The_tabs_are_the_default_first_then_the_configured_then_the_locales_the_day_has()
    {
        var day = new ChallengeDay(ChallengeFixtures.Text("L", "У"), ChallengeFixtures.Text("A"), ChallengeFixtures.Text("C"));
        var form = DayForm.From(day, "en", ["pt-BR", "en", "pt-BR"]);

        Assert.Equal(["en", "pt-BR", "uk"], form.Locales);
        Assert.Equal("en", form.ActiveLocale);
    }

    [Fact]
    public void Each_tab_edits_its_own_locale_and_the_others_stay()
    {
        var form = DayForm.From(ChallengeFixtures.Translated(), "en", ["uk", "de"]);

        form.Select("uk");
        Assert.Equal("Урок", form.Lesson);
        form.Lesson = "Новий урок";
        form.Select("de");
        form.Cheer = " Gut ";
        form.Select("en");
        var day = form.ToDay();

        Assert.Equal(("Lesson", "Новий урок"), (day.Lesson["en"], day.Lesson["uk"]));
        Assert.Equal("Gut", day.Cheer["de"]);
        Assert.False(day.Lesson.ContainsKey("de"));
    }

    [Fact]
    public void A_blank_text_of_another_locale_is_left_out_and_reported_as_a_fallback()
    {
        var form = DayForm.From(ChallengeFixtures.Translated(), "en", ["uk", "de"]);

        form.Select("uk");
        form.MicroAction = "  ";

        Assert.Equal(["micro action"], form.FallbackParts("uk"));
        Assert.Equal(["lesson", "micro action", "cheer"], form.FallbackParts("de"));
        Assert.Empty(form.FallbackParts("en"));
        Assert.False(form.ToDay().MicroAction.ContainsKey("uk"));
    }

    [Fact]
    public void Selecting_an_unknown_locale_changes_nothing()
    {
        var form = DayForm.New("en", ["uk"]);

        form.Select("fr");

        Assert.Equal("en", form.ActiveLocale);
    }
}
