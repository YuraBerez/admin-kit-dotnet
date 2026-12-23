namespace AdminKit.Data;

/// <summary>
/// A row of <c>admin.quizzes</c>: one quiz of the AdminKit.Quiz package (ADR-0021). The draft steps
/// are in <see cref="AdminQuizStep"/>; a publish copies them into an immutable <see cref="AdminQuizSnapshot"/>.
/// </summary>
internal sealed class AdminQuiz
{
    /// <summary>The quiz has no live snapshot.</summary>
    public const string DraftState = "draft";

    /// <summary>The snapshot <see cref="PublishedVersion"/> is live. The draft steps can still change.</summary>
    public const string PublishedState = "published";

    /// <summary>The longest key.</summary>
    public const int KeyMaxLength = 100;

    /// <summary>The longest title.</summary>
    public const int TitleMaxLength = 200;

    public Guid Id { get; set; }

    /// <summary>The stable key of the quiz, unique; the delivery endpoint uses it.</summary>
    public required string Key { get; set; }

    public required string Title { get; set; }

    /// <summary><see cref="DraftState"/> or <see cref="PublishedState"/>.</summary>
    public required string State { get; set; }

    /// <summary>The version of the live snapshot; null while the state is draft.</summary>
    public int? PublishedVersion { get; set; }

    /// <summary>The highest snapshot version ever made; a publish makes the next one.</summary>
    public int LastVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The actor ID of the last change.</summary>
    public required string UpdatedBy { get; set; }

    /// <summary>The concurrency token: 1 for a new row, one more for each change.</summary>
    public int Version { get; set; }
}

/// <summary>A row of <c>admin.quiz_steps</c>: one step of the draft of a quiz.</summary>
internal sealed class AdminQuizStep
{
    /// <summary>The step type of a screen with text only.</summary>
    public const string InfoType = "info";

    /// <summary>The step type with one option to choose.</summary>
    public const string SingleType = "single";

    /// <summary>The step type with many options to choose.</summary>
    public const string MultiType = "multi";

    /// <summary>The step type with a number in a range.</summary>
    public const string SliderType = "slider";

    /// <summary>The step types that the check constraint allows.</summary>
    public static readonly string[] Types = [InfoType, SingleType, MultiType, SliderType];

    /// <summary>The longest field key.</summary>
    public const int FieldKeyMaxLength = 64;

    /// <summary>The longest title.</summary>
    public const int TitleMaxLength = 500;

    /// <summary>The longest background image URL.</summary>
    public const int UrlMaxLength = 2000;

    public Guid Id { get; set; }

    public Guid QuizId { get; set; }

    /// <summary>The place in the quiz, from 0.</summary>
    public int Position { get; set; }

    /// <summary>One of <see cref="Types"/>.</summary>
    public required string Type { get; set; }

    /// <summary>The stable key of the answer; null for an info step, required for a question.</summary>
    public string? FieldKey { get; set; }

    public required string Title { get; set; }

    public string? BackgroundImageUrl { get; set; }

    /// <summary>The type-specific part as JSON: the text, the options or the slider range.</summary>
    public required string Payload { get; set; }
}

/// <summary>A row of <c>admin.quiz_snapshots</c>: the immutable document of one published version.</summary>
internal sealed class AdminQuizSnapshot
{
    public Guid Id { get; set; }

    public Guid QuizId { get; set; }

    /// <summary>The version from 1; unique for a quiz.</summary>
    public int Version { get; set; }

    /// <summary>The snapshot document as JSON.</summary>
    public required string Content { get; set; }

    public DateTimeOffset PublishedAt { get; set; }

    /// <summary>The actor ID of the publish.</summary>
    public required string PublishedBy { get; set; }
}

/// <summary>
/// A row of <c>admin.quiz_sessions</c>: the answers of one anonymous client for one quiz, checked
/// against the snapshot that the client saw. The client chooses its GUID; it proves nothing about who
/// the client is.
/// </summary>
internal sealed class AdminQuizSession
{
    public Guid Id { get; set; }

    public Guid QuizId { get; set; }

    /// <summary>The snapshot that the client answered.</summary>
    public Guid SnapshotId { get; set; }

    /// <summary>The GUID that the client made; unique for a quiz.</summary>
    public Guid ClientId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Set when the client sent the last answer; null while the session is open.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>The answers as a JSON object: the field key to the value.</summary>
    public required string Answers { get; set; }
}
