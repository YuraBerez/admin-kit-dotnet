namespace AdminKit.Challenges.Tests;

public sealed class ChallengeValidatorTests
{
    [Theory]
    [InlineData("morning", true)]
    [InlineData("7-day_reset", true)]
    [InlineData("Morning", false)]
    [InlineData("-x", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_program_key_is_a_lowercase_slug(string? key, bool valid) =>
        Assert.Equal(valid, ChallengeValidator.IsProgramKey(key));

    [Theory]
    [InlineData("en", true)]
    [InlineData("uk", true)]
    [InlineData("pt-BR", true)]
    [InlineData("zh-Hant-TW", true)]
    [InlineData("EN", false)]
    [InlineData("e", false)]
    [InlineData("en_US", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_locale_is_a_language_tag(string? locale, bool valid) =>
        Assert.Equal(valid, ChallengeValidator.IsLocale(locale));

    [Theory]
    [InlineData("pt-br", "pt-BR")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("PT-BR", "pt-BR")]
    [InlineData("EN", "en")]
    [InlineData("zh-hant-tw", "zh-Hant-TW")]
    [InlineData("es-419", "es-419")]
    public void A_locale_tag_gets_the_canonical_case(string locale, string expected) =>
        Assert.Equal(expected, ChallengeValidator.NormalizeLocale(locale));

    [Fact]
    public void Tags_that_differ_only_in_case_collapse_to_one_key_in_each_text()
    {
        var day = new ChallengeDay(
            new Dictionary<string, string> { ["en"] = "Lesson", ["pt-br"] = "A", ["pt-BR"] = "B" },
            ChallengeFixtures.Text("Do it"),
            ChallengeFixtures.Text("Well done"));

        var normalized = Assert.Single(ChallengeValidator.NormalizeDays([day]));

        Assert.Equal(["en", "pt-BR"], normalized.Lesson.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(ChallengeValidator.ValidateDays([normalized], "en"));
    }

    [Theory]
    [InlineData("sunrise", true)]
    [InlineData("a_b-1", true)]
    [InlineData("Sunrise", false)]
    [InlineData("a b", false)]
    public void An_art_key_is_a_lowercase_slug(string key, bool valid) =>
        Assert.Equal(valid, ChallengeValidator.IsArtKey(key));

    [Fact]
    public void The_header_checks_the_key_the_title_and_the_locale()
    {
        Assert.Empty(ChallengeValidator.ValidateHeader("morning", "Morning", "en", checkKey: true));
        Assert.Single(ChallengeValidator.ValidateHeader("Bad Key", "Morning", "en", checkKey: true));
        Assert.Empty(ChallengeValidator.ValidateHeader("Bad Key", "Morning", null, checkKey: false));
        Assert.Single(ChallengeValidator.ValidateHeader("morning", "  ", "en", checkKey: true));
        Assert.Single(ChallengeValidator.ValidateHeader("morning", new string('x', 201), "en", checkKey: true));
        Assert.Single(ChallengeValidator.ValidateHeader("morning", "Morning", "EN", checkKey: true));
    }

    [Fact]
    public void Valid_days_with_translations_pass()
    {
        Assert.Empty(ChallengeValidator.ValidateDays([ChallengeFixtures.Day(), ChallengeFixtures.Translated()], "en"));
        Assert.Empty(ChallengeValidator.ValidateDays([], "en"));
    }

    [Fact]
    public void Each_text_needs_the_default_locale()
    {
        var day = new ChallengeDay(ChallengeFixtures.Text("L"), new Dictionary<string, string> { ["uk"] = "Дія" }, ChallengeFixtures.Text("  "));

        var problems = ChallengeValidator.ValidateDays([day], "en");

        Assert.Equal(2, problems.Count);
        Assert.All(problems, p => Assert.StartsWith("Day 1:", p, StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("micro action", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("cheer", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bad_locale_tag_a_long_text_a_bad_art_key_and_too_many_days_are_reported()
    {
        var badLocale = new ChallengeDay(new Dictionary<string, string> { ["en"] = "L", ["EN_us"] = "x" }, ChallengeFixtures.Text("A"), ChallengeFixtures.Text("C"));
        var longText = new ChallengeDay(ChallengeFixtures.Text(new string('x', ChallengeValidator.LessonMaxLength + 1)), ChallengeFixtures.Text(new string('x', ChallengeValidator.ShortTextMaxLength + 1)), ChallengeFixtures.Text("C"), "Bad Art");

        Assert.Single(ChallengeValidator.ValidateDays([badLocale], "en"));
        Assert.Equal(3, ChallengeValidator.ValidateDays([longText], "en").Count);
        var many = Enumerable.Repeat(ChallengeFixtures.Day(), ChallengeValidator.MaxDays + 1).ToList();
        Assert.Single(ChallengeValidator.ValidateDays(many, "en"));
    }

    [Fact]
    public void Too_many_locales_in_one_text_are_reported()
    {
        var locales = Enumerable.Range(0, ChallengeValidator.MaxLocales).Select(i => "a" + (char)('a' + (i % 26)) + (i >= 26 ? "-x" + i : string.Empty)).Distinct().ToDictionary(l => l, _ => "t");
        locales["en"] = "t";
        locales["fr"] = "t";
        var day = new ChallengeDay(locales, ChallengeFixtures.Text("A"), ChallengeFixtures.Text("C"));

        Assert.Contains(ChallengeValidator.ValidateDays([day], "en"), p => p.Contains("more than", StringComparison.Ordinal));
    }

    [Fact]
    public void A_null_text_is_a_missing_default_locale_not_a_crash()
    {
        var day = new ChallengeDay(null!, ChallengeFixtures.Text("A"), ChallengeFixtures.Text("C"));

        Assert.Single(ChallengeValidator.ValidateDays([day], "en"));
    }
}
