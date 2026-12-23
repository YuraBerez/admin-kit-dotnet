using System.Text.Json;
using AdminKit.Data;

namespace AdminKit.Quiz.Tests;

public sealed class QuizModuleTests
{
    [Fact]
    public void The_module_has_a_reserved_prefix_ID_and_two_permissions_in_it()
    {
        var module = new QuizModule();

        Assert.Equal("adminkit_quiz", module.Id);
        Assert.StartsWith(module.Id + ".", QuizPermissions.View, StringComparison.Ordinal);
        Assert.StartsWith(module.Id + ".", QuizPermissions.Manage, StringComparison.Ordinal);
        Assert.NotEmpty(module.DisplayName);
    }

    [Fact]
    public void AddQuiz_refuses_a_null_builder()
    {
        Assert.Throws<ArgumentNullException>(() => AdminKitBuilderQuizExtensions.AddQuiz(null!));
    }

    [Fact]
    public void A_snapshot_survives_a_JSON_round_trip_and_leaves_out_null_parts()
    {
        var snapshot = QuizFixtures.Snapshot(QuizFixtures.Info(), QuizFixtures.Single(), QuizFixtures.Slider());

        var json = QuizJson.Write(snapshot);
        var back = QuizJson.Read<QuizSnapshot>(json);

        Assert.Equal(snapshot.Steps.Count, back.Steps.Count);
        Assert.Equal(snapshot.Steps[1].Options, back.Steps[1].Options, (a, b) => a.Key == b.Key && a.Label == b.Label);
        Assert.Equal(snapshot.Steps[2].Slider, back.Steps[2].Slider);
        Assert.DoesNotContain("backgroundImageUrl", json, StringComparison.Ordinal);
        Assert.Contains("\"schemaVersion\":1", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_an_empty_document_fails()
    {
        Assert.Throws<JsonException>(() => QuizJson.Read<QuizSnapshot>("null"));
    }

    [Fact]
    public void The_step_types_are_the_four_of_the_ADR()
    {
        Assert.Equal(["info", "single", "multi", "slider"], AdminQuizStep.Types);
    }

    [Fact]
    public void Quiz_exceptions_carry_the_kind_and_the_problems()
    {
        var error = new QuizException(QuizError.Invalid, ["one", "two"]);

        Assert.Equal(QuizError.Invalid, error.Kind);
        Assert.Equal("one two", error.Message);
        Assert.Equal(2, error.Problems.Count);
    }
}
