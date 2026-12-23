using AdminKit.Data;
using AdminKit.Quiz.Pages;

namespace AdminKit.Quiz.Tests;

public sealed class StepFormTests
{
    [Fact]
    public void A_new_choice_step_starts_with_two_options_with_distinct_keys()
    {
        var form = StepForm.New(AdminQuizStep.SingleType);

        Assert.Equal(["option-1", "option-2"], form.Options.Select(o => o.Key));
        Assert.True(form.IsChoice);
        Assert.True(form.HasFieldKey);
    }

    [Fact]
    public void A_new_option_skips_a_key_that_is_taken()
    {
        var form = StepForm.New(AdminQuizStep.MultiType);
        form.Options[0].Key = "option-3";

        var added = form.AddOption();

        Assert.Equal("option-4", added.Key);
        Assert.Equal(3, form.Options.Count);
    }

    [Theory]
    [InlineData(AdminQuizStep.InfoType)]
    [InlineData(AdminQuizStep.SingleType)]
    [InlineData(AdminQuizStep.MultiType)]
    [InlineData(AdminQuizStep.SliderType)]
    public void A_step_survives_the_round_trip_through_the_form(string type)
    {
        var step = type switch
        {
            AdminQuizStep.InfoType => QuizFixtures.Info(),
            AdminQuizStep.SingleType => QuizFixtures.Single() with { BackgroundImageUrl = "https://example.com/a.png" },
            AdminQuizStep.MultiType => QuizFixtures.Multi(),
            _ => QuizFixtures.Slider(),
        };

        var back = StepForm.From(step).ToStep();

        Assert.Equal(step with { Options = null, Slider = null }, back with { Options = null, Slider = null });
        Assert.Equal(step.Options?.Select(o => (o.Key, o.Label)), back.Options?.Select(o => (o.Key, o.Label)));
        Assert.Equal(step.Slider, back.Slider);
    }

    [Fact]
    public void Parts_of_another_type_and_blank_texts_are_left_out()
    {
        var form = StepForm.New(AdminQuizStep.InfoType);
        form.Title = "  Hello ";
        form.FieldKey = "ignored";
        form.Text = "   ";
        form.BackgroundImageUrl = "";

        var step = form.ToStep();

        Assert.Equal("Hello", step.Title);
        Assert.Null(step.FieldKey);
        Assert.Null(step.Text);
        Assert.Null(step.BackgroundImageUrl);
        Assert.Null(step.Options);
        Assert.Null(step.Slider);
    }

    [Fact]
    public void A_cleared_slider_number_is_reported_by_name_and_not_taken_for_zero()
    {
        var form = StepForm.New(AdminQuizStep.SliderType);
        form.Min = null;
        form.Step = null;

        var problems = form.InputProblems();

        Assert.Equal(2, problems.Count);
        Assert.Contains("Slider min", problems[0], StringComparison.Ordinal);
        Assert.Contains("Slider step", problems[1], StringComparison.Ordinal);
        Assert.Empty(StepForm.New(AdminQuizStep.SliderType).InputProblems());
        Assert.Empty(StepForm.New(AdminQuizStep.InfoType).InputProblems());
    }
}
