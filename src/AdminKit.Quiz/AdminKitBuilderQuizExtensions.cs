namespace AdminKit;

/// <summary>Adds the quiz module to AdminKit.</summary>
public static class AdminKitBuilderQuizExtensions
{
    /// <summary>
    /// Adds the quiz module (module ID <c>adminkit_quiz</c>, permissions <c>adminkit_quiz.view</c> and
    /// <c>adminkit_quiz.manage</c>). The quizzes, their published snapshots and the answer sessions are stored
    /// in the AdminKit database; the migrations of the database provider package create the tables.
    /// This version has the storage and the rules only; the admin pages and the delivery endpoint come in later versions.
    /// </summary>
    /// <param name="builder">The AdminKit builder.</param>
    /// <returns>The AdminKit builder.</returns>
    public static AdminKitBuilder AddQuiz(this AdminKitBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddModule(new Quiz.QuizModule());
    }
}
