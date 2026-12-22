using AdminKit.Data;

namespace AdminKit.Quiz.Tests;

internal static class QuizFixtures
{
    public static QuizStep Info(string text = "Welcome") => new(AdminQuizStep.InfoType, null, "Hello", text);

    public static QuizStep Single(string field = "plan", string title = "Pick one") =>
        new(AdminQuizStep.SingleType, field, title, Options: [new("a", "Option A"), new("b", "Option B")]);

    public static QuizStep Multi(string field = "topics") =>
        new(AdminQuizStep.MultiType, field, "Pick some", Options: [new("x", "X"), new("y", "Y"), new("z", "Z")]);

    public static QuizStep Slider(string field = "level", int min = 0, int max = 10, int step = 2) =>
        new(AdminQuizStep.SliderType, field, "How much", Slider: new QuizSlider(min, max, step, "Low", "High"));

    public static QuizSnapshot Snapshot(params QuizStep[] steps) => new(QuizSnapshot.CurrentSchemaVersion, "onboarding", "Onboarding", 1, steps);
}
