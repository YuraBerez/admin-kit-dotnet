namespace AdminKit.Data;

/// <summary>
/// A row of <c>admin.challenge_programs</c>: one challenge program of the AdminKit.Challenges package
/// (ADR-0022). The draft days are in <see cref="AdminChallengeDay"/>; a publish copies them into an
/// immutable <see cref="AdminChallengeSnapshot"/>.
/// </summary>
internal sealed class AdminChallengeProgram
{
    /// <summary>The program has no live snapshot.</summary>
    public const string DraftState = "draft";

    /// <summary>The snapshot <see cref="PublishedVersion"/> is live. The draft days can still change.</summary>
    public const string PublishedState = "published";

    /// <summary>The longest key.</summary>
    public const int KeyMaxLength = 100;

    /// <summary>The longest title.</summary>
    public const int TitleMaxLength = 200;

    /// <summary>The longest locale tag.</summary>
    public const int LocaleMaxLength = 16;

    public Guid Id { get; set; }

    /// <summary>The stable key of the program, unique; hosts address a program by it.</summary>
    public required string Key { get; set; }

    /// <summary>The name of the program in the admin.</summary>
    public required string Title { get; set; }

    /// <summary>The locale that every text of every day must have; fixed when the program is created.</summary>
    public required string DefaultLocale { get; set; }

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

/// <summary>A row of <c>admin.challenge_days</c>: one day of the draft of a program.</summary>
internal sealed class AdminChallengeDay
{
    /// <summary>The longest art key.</summary>
    public const int ArtKeyMaxLength = 64;

    public Guid Id { get; set; }

    public Guid ProgramId { get; set; }

    /// <summary>The place in the program, from 0; day number is the position plus one.</summary>
    public int Position { get; set; }

    /// <summary>The optional key of the art of the day (the host maps it to an image).</summary>
    public string? ArtKey { get; set; }

    /// <summary>The texts as JSON: the lesson, the micro action and the cheer, each a map of locale to text.</summary>
    public required string Payload { get; set; }
}

/// <summary>A row of <c>admin.challenge_snapshots</c>: the immutable document of one published version.</summary>
internal sealed class AdminChallengeSnapshot
{
    public Guid Id { get; set; }

    public Guid ProgramId { get; set; }

    /// <summary>The version from 1; unique for a program.</summary>
    public int Version { get; set; }

    /// <summary>The snapshot document as JSON.</summary>
    public required string Content { get; set; }

    public DateTimeOffset PublishedAt { get; set; }

    /// <summary>The actor ID of the publish.</summary>
    public required string PublishedBy { get; set; }
}
