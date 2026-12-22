namespace AdminKit.Quiz.Tests;

public sealed class QuizModelTests
{
    [Fact]
    public void A_valid_snapshot_round_trips()
    {
        var snapshot = QuizFixtures.Snapshot(QuizFixtures.Info(), QuizFixtures.Single(), QuizFixtures.Slider());

        var read = QuizJson.ReadSnapshot(QuizJson.Write(snapshot));

        Assert.Equal(3, read.Steps.Count);
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"quizKey":"q","title":"T","version":1,"steps":[]}""")]
    [InlineData("""{"schemaVersion":1,"quizKey":"q","title":"T","version":1}""")]
    [InlineData("""{"schemaVersion":1,"quizKey":"q","title":"T","version":1,"steps":[{"type":"single","fieldKey":"a","title":"x"}]}""")]
    [InlineData("""{"schemaVersion":1,"quizKey":"q","title":"T","version":1,"steps":[{"type":"slider","fieldKey":"a","title":"x"}]}""")]
    [InlineData("""{"schemaVersion":1,"quizKey":"q","title":"T","version":1,"steps":[{"type":"weird","title":"x"}]}""")]
    [InlineData("""{"schemaVersion":"one"}""")]
    [InlineData("null")]
    public void A_snapshot_of_the_wrong_shape_is_reported_as_invalid(string json)
    {
        Assert.ThrowsAny<InvalidDataException>(() => QuizJson.ReadSnapshot(json));
    }
}
