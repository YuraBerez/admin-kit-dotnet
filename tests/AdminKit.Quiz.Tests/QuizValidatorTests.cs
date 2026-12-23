using AdminKit.Data;

namespace AdminKit.Quiz.Tests;

public sealed class QuizValidatorTests
{
    [Fact]
    public void A_quiz_with_every_step_type_is_valid()
    {
        var steps = new[] { QuizFixtures.Info(), QuizFixtures.Single(), QuizFixtures.Multi(), QuizFixtures.Slider() };

        Assert.Empty(QuizValidator.ValidateSteps(steps));
    }

    [Fact]
    public void An_empty_draft_is_valid_to_save()
    {
        Assert.Empty(QuizValidator.ValidateSteps([]));
    }

    [Theory]
    [InlineData("onboarding", true)]
    [InlineData("a", true)]
    [InlineData("a-b_c1", true)]
    [InlineData("", false)]
    [InlineData("Onboarding", false)]
    [InlineData("-x", false)]
    [InlineData("a b", false)]
    [InlineData(null, false)]
    public void Quiz_keys_are_lowercase_slugs(string? key, bool valid)
    {
        Assert.Equal(valid, QuizValidator.IsQuizKey(key));
        Assert.Equal(valid ? 0 : 1, QuizValidator.ValidateHeader(key, "Title", checkKey: true).Count);
    }

    [Fact]
    public void The_key_is_not_checked_when_the_caller_does_not_ask()
    {
        Assert.Empty(QuizValidator.ValidateHeader(null, "Title", checkKey: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_title_is_required(string? title)
    {
        Assert.Single(QuizValidator.ValidateHeader("a", title, checkKey: true));
    }

    [Fact]
    public void A_title_has_a_length_limit()
    {
        Assert.Single(QuizValidator.ValidateHeader("a", new string('t', AdminQuiz.TitleMaxLength + 1), checkKey: true));
        Assert.Empty(QuizValidator.ValidateHeader("a", new string('t', AdminQuiz.TitleMaxLength), checkKey: true));
    }

    [Fact]
    public void Too_many_steps_are_refused()
    {
        var steps = Enumerable.Range(0, QuizValidator.MaxSteps + 1).Select(_ => QuizFixtures.Info()).ToList();

        Assert.Contains(QuizValidator.ValidateSteps(steps), p => p.Contains("at most", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unknown_step_type_is_refused()
    {
        var problems = QuizValidator.ValidateSteps([new QuizStep("matrix", "k", "T")]);

        Assert.Contains(problems, p => p.Contains("'matrix'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_step_title_is_required_and_limited()
    {
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info() with { Title = " " }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info() with { Title = new string('t', AdminQuizStep.TitleMaxLength + 1) }]));
    }

    [Fact]
    public void A_text_has_a_length_limit()
    {
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info(new string('t', QuizValidator.TextMaxLength + 1))]));
    }

    [Fact]
    public void An_info_step_needs_a_text_and_has_no_question_parts()
    {
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info(" ")]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info() with { FieldKey = "k" }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info() with { Options = [new("a", "A")] }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info() with { Slider = new QuizSlider(0, 1, 1) }]));
    }

    [Theory]
    [InlineData("https://example.com/a.png", true)]
    [InlineData("http://example.com/a.png", true)]
    [InlineData("/static/a.png", true)]
    [InlineData("//example.com/a.png", false)]
    [InlineData("/a\\b", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ftp://example.com/a.png", false)]
    [InlineData("a.png", false)]
    [InlineData("https://example.com/a b.png", false)]
    public void A_background_image_must_be_an_http_URL_or_a_host_path(string url, bool valid)
    {
        var problems = QuizValidator.ValidateSteps([QuizFixtures.Info() with { BackgroundImageUrl = url }]);

        Assert.Equal(valid, problems.Count == 0);
    }

    [Fact]
    public void A_background_image_URL_has_a_length_limit()
    {
        var url = "https://example.com/" + new string('a', AdminQuizStep.UrlMaxLength);

        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Info() with { BackgroundImageUrl = url }]));
    }

    [Theory]
    [InlineData("plan", true)]
    [InlineData("plan_2", true)]
    [InlineData("Plan", false)]
    [InlineData("2plan", false)]
    [InlineData("a-b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_question_needs_a_valid_field_key(string? field, bool valid)
    {
        var problems = QuizValidator.ValidateSteps([QuizFixtures.Single() with { FieldKey = field }]);

        Assert.Equal(valid, problems.Count == 0);
    }

    [Fact]
    public void Field_keys_are_unique_in_a_quiz()
    {
        var problems = QuizValidator.ValidateSteps([QuizFixtures.Single("same"), QuizFixtures.Slider("same")]);

        Assert.Contains(problems, p => p.Contains("'same'", StringComparison.Ordinal));
    }

    [Fact]
    public void Choice_steps_need_two_to_twenty_options_with_unique_keys_and_labels()
    {
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Single() with { Options = [new("a", "A")] }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Single() with { Options = null }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Single() with { Options = [.. Enumerable.Range(0, 21).Select(i => new QuizOption($"o{i}", "L"))] }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Single() with { Options = [new("a", "A"), new("a", "B")] }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Single() with { Options = [new("a", "A"), new("B!", "B")] }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Single() with { Options = [new("a", "A"), new("b", " ")] }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Single() with { Slider = new QuizSlider(0, 1, 1) }]));
    }

    [Theory]
    [InlineData(0, 10, 1, true)]
    [InlineData(-5, 5, 5, true)]
    [InlineData(0, 0, 1, false)]
    [InlineData(5, 1, 1, false)]
    [InlineData(0, 10, 0, false)]
    [InlineData(0, 10, -1, false)]
    [InlineData(0, 10, 3, false)]
    [InlineData(0, 5000, 1, false)]
    [InlineData(int.MinValue, int.MaxValue, 1, false)]
    public void A_slider_needs_a_range_and_a_step_that_fits(int min, int max, int step, bool valid)
    {
        var problems = QuizValidator.ValidateSteps([QuizFixtures.Slider("s", min, max, step)]);

        Assert.Equal(valid, problems.Count == 0);
    }

    [Fact]
    public void A_slider_needs_its_range_and_has_no_options_and_short_labels()
    {
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Slider() with { Slider = null }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Slider() with { Options = [new("a", "A")] }]));
        Assert.Single(QuizValidator.ValidateSteps([QuizFixtures.Slider() with { Slider = new QuizSlider(0, 10, 1, new string('l', 201), null) }]));
    }

    [Fact]
    public void Problems_name_the_step()
    {
        var problems = QuizValidator.ValidateSteps([QuizFixtures.Info(), QuizFixtures.Single() with { Title = "" }]);

        Assert.StartsWith("Step 2:", Assert.Single(problems), StringComparison.Ordinal);
    }
}
