namespace AdminKit;

/// <summary>Adds the quiz module to AdminKit.</summary>
public static class AdminKitBuilderQuizExtensions
{
    /// <summary>
    /// Adds the quiz module (module ID <c>adminkit_quiz</c>, permissions <c>adminkit_quiz.view</c> and
    /// <c>adminkit_quiz.manage</c>). The quizzes, their published snapshots and the answer sessions are stored
    /// in the AdminKit database; the migrations of the database provider package create the tables.
    /// It also adds <see cref="Quiz.QuizDelivery"/> (the published quiz and the answers intake); map the endpoints with
    /// <c>MapQuizEndpoints</c> and receive the answers by registering an <see cref="Quiz.IQuizAnswersHandler"/>.
    /// </summary>
    /// <param name="builder">The AdminKit builder.</param>
    /// <returns>The AdminKit builder.</returns>
    public static AdminKitBuilder AddQuiz(this AdminKitBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddModule(new Quiz.QuizModule());
    }
}
