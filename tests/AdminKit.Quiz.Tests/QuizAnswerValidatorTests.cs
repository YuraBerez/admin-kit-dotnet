namespace AdminKit.Quiz.Tests;

public sealed class QuizAnswerValidatorTests
{
    private static readonly QuizSnapshot Snapshot = QuizFixtures.Snapshot(QuizFixtures.Info(), QuizFixtures.Single(), QuizFixtures.Multi(), QuizFixtures.Slider());

    private static List<string> Check(string json, bool complete = false) => QuizAnswerValidator.Validate(Snapshot, json, complete);

    [Fact]
    public void A_complete_valid_answer_set_passes()
    {
        Assert.Empty(Check("""{"plan":"a","topics":["x","z"],"level":4}""", complete: true));
    }

    [Fact]
    public void A_partial_set_passes_until_it_must_be_complete()
    {
        Assert.Empty(Check("""{"plan":"b"}"""));
        Assert.Empty(Check("{}"));
        var problems = Check("""{"plan":"b"}""", complete: true);
        Assert.Equal(["'topics' has no answer.", "'level' has no answer."], problems);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    public void The_document_must_be_a_JSON_object(string json)
    {
        Assert.Single(Check(json));
    }

    [Fact]
    public void A_lone_surrogate_is_an_invalid_answer_not_an_exception()
    {
        Assert.Equal(["The answers are not valid JSON."], Check("{\"plan\":\"\ud800\"}"));
    }

    [Fact]
    public void The_size_limit_counts_UTF8_bytes_not_chars()
    {
        // 'я' has 2 bytes in UTF-8: the char count is under the limit, the byte count is over it.
        var json = "{\"plan\":\"" + new string('я', (QuizAnswerValidator.MaxBytes / 2) - 5) + "\"}";
        Assert.True(json.Length < QuizAnswerValidator.MaxBytes);

        Assert.Equal(["The answers are too large."], Check(json));
    }

    [Fact]
    public void A_document_over_the_size_limit_is_refused()
    {
        var json = "{\"plan\":\"" + new string('a', QuizAnswerValidator.MaxBytes) + "\"}";

        Assert.Equal(["The answers are too large."], Check(json));
    }

    [Fact]
    public void An_unknown_key_and_an_answer_to_an_info_step_are_refused()
    {
        Assert.Single(Check("""{"nope":1}"""));
        Assert.Single(Check("""{"hello":"x"}"""));
    }

    [Fact]
    public void A_repeated_key_is_refused()
    {
        Assert.Contains(Check("""{"plan":"a","plan":"b"}"""), p => p.Contains("twice", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"plan":"c"}""")]
    [InlineData("""{"plan":1}""")]
    [InlineData("""{"plan":["a"]}""")]
    [InlineData("""{"plan":null}""")]
    public void A_single_choice_needs_one_option_key(string json)
    {
        Assert.Single(Check(json));
    }

    [Theory]
    [InlineData("""{"topics":"x"}""")]
    [InlineData("""{"topics":[]}""")]
    [InlineData("""{"topics":["x","x"]}""")]
    [InlineData("""{"topics":["q"]}""")]
    [InlineData("""{"topics":[1]}""")]
    public void A_multi_choice_needs_different_option_keys(string json)
    {
        Assert.Single(Check(json));
    }

    [Theory]
    [InlineData("""{"level":3}""")]
    [InlineData("""{"level":-2}""")]
    [InlineData("""{"level":12}""")]
    [InlineData("""{"level":2.5}""")]
    [InlineData("""{"level":"2"}""")]
    [InlineData("""{"level":99999999999}""")]
    public void A_slider_needs_a_whole_number_on_the_grid(string json)
    {
        Assert.Single(Check(json));
    }

    [Theory]
    [InlineData("""{"level":0}""")]
    [InlineData("""{"level":10}""")]
    public void A_slider_accepts_both_ends(string json)
    {
        Assert.Empty(Check(json));
    }
}
