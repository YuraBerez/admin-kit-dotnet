using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Quiz;

/// <summary>The kind of a quiz error.</summary>
internal enum QuizError
{
    /// <summary>The input breaks a rule of <see cref="QuizValidator"/>.</summary>
    Invalid,

    /// <summary>The quiz does not exist.</summary>
    NotFound,

    /// <summary>Another change came first (the version differs) or the key exists.</summary>
    Conflict,
}

/// <summary>A refused change of a quiz.</summary>
internal sealed class QuizException(QuizError kind, IReadOnlyList<string> problems)
    : Exception(string.Join(" ", problems))
{
    public QuizError Kind { get; } = kind;

    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>The operations that the admin service needs from the storage of the quizzes.</summary>
internal interface IQuizStore
{
    /// <summary>All quizzes, by title.</summary>
    Task<IReadOnlyList<QuizSummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>The quiz with its draft steps, or null.</summary>
    Task<QuizDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Creates an empty draft quiz.</summary>
    Task<QuizSummary> CreateAsync(string key, string title, string actor, CancellationToken cancellationToken);

    /// <summary>Replaces the title and the draft steps.</summary>
    Task<QuizSummary> SaveDraftAsync(Guid id, int expectedVersion, string title, IReadOnlyList<QuizStep> steps, string actor, CancellationToken cancellationToken);

    /// <summary>Makes a snapshot of the draft and makes it the live version.</summary>
    Task<QuizSummary> PublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken);

    /// <summary>Stops serving the live snapshot.</summary>
    Task<QuizSummary> UnpublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken);

    /// <summary>Deletes a quiz that was never published.</summary>
    Task DeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken);
}

/// <summary>
/// The storage of the quizzes (ADR-0021): the draft, the publish lifecycle and the snapshots. Each
/// change runs in one unit of work and checks the version of the quiz that the caller read, so two
/// admins cannot overwrite each other. The caller writes the audit entry (the admin pages, a later issue).
/// </summary>
internal sealed class QuizStore(AdminUnitOfWork unitOfWork, AdminDbContextFactory contexts, TimeProvider time) : IQuizStore, IQuizDeliveryStore
{
    /// <summary>All quizzes, by title.</summary>
    public async Task<IReadOnlyList<QuizSummary>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.Quizzes.AsNoTracking().OrderBy(q => q.Title).ThenBy(q => q.Key).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(Summary)];
    }

    /// <summary>The quiz with its draft steps, or null.</summary>
    public async Task<QuizDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var quiz = await context.Quizzes.AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, cancellationToken).ConfigureAwait(false);
        if (quiz is null)
        {
            return null;
        }

        return new QuizDraft(Summary(quiz), await ReadStepsAsync(context, id, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The live snapshot of the quiz with <paramref name="key"/>, or null when it is not published.</summary>
    public async Task<(Guid SnapshotId, QuizSnapshot Snapshot)?> GetPublishedAsync(string key, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var row = await (
            from quiz in context.Quizzes.AsNoTracking()
            join snapshot in context.QuizSnapshots.AsNoTracking() on new { quiz.Id, Version = quiz.PublishedVersion!.Value } equals new { Id = snapshot.QuizId, snapshot.Version }
            where quiz.Key == key && quiz.State == AdminQuiz.PublishedState
            select new { snapshot.Id, snapshot.Content }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return row is null ? null : (row.Id, QuizJson.ReadSnapshot(row.Content));
    }

    /// <summary>The snapshot with <paramref name="snapshotId"/> (a session keeps the one that it answered), or null.</summary>
    public async Task<QuizSnapshot?> GetSnapshotAsync(Guid snapshotId, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var content = await context.QuizSnapshots.AsNoTracking().Where(s => s.Id == snapshotId).Select(s => s.Content).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return content is null ? null : QuizJson.ReadSnapshot(content);
    }

    /// <summary>Creates an empty draft quiz.</summary>
    /// <exception cref="QuizException">The key or title is invalid, or the key exists.</exception>
    public async Task<QuizSummary> CreateAsync(string key, string title, string actor, CancellationToken cancellationToken)
    {
        Throw(QuizValidator.ValidateHeader(key, title, checkKey: true));
        var now = time.GetUtcNow();
        var row = new AdminQuiz
        {
            Id = Guid.CreateVersion7(),
            Key = key,
            Title = title.Trim(),
            State = AdminQuiz.DraftState,
            CreatedAt = now,
            UpdatedAt = now,
            UpdatedBy = actor,
            Version = 1,
        };
        await RunAsync(async (context, ct) =>
        {
            context.Quizzes.Add(row);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return Summary(row);
    }

    /// <summary>Replaces the title and the draft steps. A published quiz keeps serving its snapshot.</summary>
    /// <exception cref="QuizException">Invalid input, a missing quiz or a changed version.</exception>
    public async Task<QuizSummary> SaveDraftAsync(Guid id, int expectedVersion, string title, IReadOnlyList<QuizStep> steps, string actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var problems = QuizValidator.ValidateHeader(null, title, checkKey: false);
        problems.AddRange(QuizValidator.ValidateSteps(steps));
        Throw(problems);
        QuizSummary? result = null;
        await RunAsync(async (context, ct) =>
        {
            var quiz = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            await context.QuizSteps.Where(s => s.QuizId == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            context.QuizSteps.AddRange(steps.Select((s, i) => new AdminQuizStep
            {
                Id = Guid.CreateVersion7(),
                QuizId = id,
                Position = i,
                Type = s.Type,
                FieldKey = s.FieldKey,
                Title = s.Title.Trim(),
                BackgroundImageUrl = s.BackgroundImageUrl,
                Payload = QuizJson.Write(new QuizStepPayload(s.Text, s.Options, s.Slider)),
            }));
            Touch(quiz, actor);
            quiz.Title = title.Trim();
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            result = Summary(quiz);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    /// <summary>
    /// Makes a snapshot of the draft and makes it the live version (the next version number). The snapshot
    /// never changes after this call.
    /// </summary>
    /// <exception cref="QuizException">The draft is empty or invalid, the quiz is missing, or the version changed.</exception>
    public async Task<QuizSummary> PublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
    {
        QuizSummary? result = null;
        await RunAsync(async (context, ct) =>
        {
            var quiz = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            var steps = await ReadStepsAsync(context, id, ct).ConfigureAwait(false);
            var problems = QuizValidator.ValidateHeader(quiz.Key, quiz.Title, checkKey: true);
            problems.AddRange(QuizValidator.ValidateSteps(steps));
            if (steps.Count == 0)
            {
                problems.Add("A quiz needs at least one step to be published.");
            }

            Throw(problems);
            var version = quiz.LastVersion + 1;
            var now = time.GetUtcNow();
            context.QuizSnapshots.Add(new AdminQuizSnapshot
            {
                Id = Guid.CreateVersion7(),
                QuizId = id,
                Version = version,
                Content = QuizJson.Write(new QuizSnapshot(QuizSnapshot.CurrentSchemaVersion, quiz.Key, quiz.Title, version, steps)),
                PublishedAt = now,
                PublishedBy = actor,
            });
            quiz.LastVersion = version;
            quiz.PublishedVersion = version;
            quiz.State = AdminQuiz.PublishedState;
            Touch(quiz, actor);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            result = Summary(quiz);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    /// <summary>Stops serving the live snapshot. The snapshots and the sessions stay.</summary>
    /// <exception cref="QuizException">The quiz is missing or the version changed.</exception>
    public async Task<QuizSummary> UnpublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
    {
        QuizSummary? result = null;
        await RunAsync(async (context, ct) =>
        {
            var quiz = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            quiz.State = AdminQuiz.DraftState;
            quiz.PublishedVersion = null;
            Touch(quiz, actor);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            result = Summary(quiz);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    /// <summary>
    /// Deletes a quiz that was never published, with its draft steps. A quiz that is or ever was published
    /// keeps its snapshots and sessions, so it cannot be deleted (unpublish it instead).
    /// </summary>
    /// <exception cref="QuizException">The quiz is missing, the version changed, or the quiz was published.</exception>
    public Task DeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken) =>
        RunAsync(async (context, ct) =>
        {
            var quiz = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            if (quiz.LastVersion > 0 || quiz.State == AdminQuiz.PublishedState)
            {
                throw new QuizException(QuizError.Conflict, ["A quiz that was published cannot be deleted: its snapshots and answers are kept. Unpublish it instead."]);
            }

            context.Quizzes.Remove(quiz);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>
    /// Stores the answers of a client: inserts the session, or replaces the answers of the session of this
    /// client, sets it to <paramref name="snapshotId"/> and updates the times (ADR-0021: one session for each
    /// quiz and client, over all versions). A partial send (<paramref name="complete"/> false) replaces the answers
    /// and clears <c>CompletedAt</c>: the session is no longer complete. In the same unit of work the quiz row is
    /// locked (so a concurrent publish, unpublish or first send of the same client waits) and the quiz is checked to
    /// be still published with <paramref name="snapshotId"/> as the live snapshot; otherwise nothing is stored.
    /// </summary>
    public async Task<QuizSaveOutcome> SaveSessionAsync(string quizKey, Guid snapshotId, Guid clientId, string answersJson, bool complete, CancellationToken cancellationToken)
    {
        var outcome = QuizSaveOutcome.Saved;
        try
        {
            await RunAsync(async (context, ct) =>
            {
                // A write lock on the quiz row serializes the writers of this quiz in the unit of work, so no
                // unique-index conflict and no stale read of the published state can happen after this line.
                var locked = await context.Quizzes.Where(q => q.Key == quizKey).ExecuteUpdateAsync(u => u.SetProperty(q => q.Key, q => q.Key), ct).ConfigureAwait(false);
                if (locked == 0)
                {
                    outcome = QuizSaveOutcome.NotPublished;
                    return;
                }

                var quiz = await context.Quizzes.AsNoTracking().SingleAsync(q => q.Key == quizKey, ct).ConfigureAwait(false);
                if (quiz.State != AdminQuiz.PublishedState || quiz.PublishedVersion is not { } published)
                {
                    outcome = QuizSaveOutcome.NotPublished;
                    return;
                }

                var live = await context.QuizSnapshots.AsNoTracking().Where(s => s.QuizId == quiz.Id && s.Version == published).Select(s => (Guid?)s.Id).SingleOrDefaultAsync(ct).ConfigureAwait(false);
                if (live != snapshotId)
                {
                    outcome = QuizSaveOutcome.VersionMismatch;
                    return;
                }

                var now = time.GetUtcNow();
                var session = await context.QuizSessions.SingleOrDefaultAsync(s => s.QuizId == quiz.Id && s.ClientId == clientId, ct).ConfigureAwait(false);
                if (session is null)
                {
                    session = new AdminQuizSession { Id = Guid.CreateVersion7(), QuizId = quiz.Id, ClientId = clientId, CreatedAt = now, Answers = answersJson };
                    context.QuizSessions.Add(session);
                }

                session.SnapshotId = snapshotId;
                session.Answers = answersJson;
                session.UpdatedAt = now;
                session.CompletedAt = complete ? now : null;
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (QuizException ex) when (ex.Kind == QuizError.Conflict)
        {
            // Not expected (the row lock prevents it); the client fetches the quiz again and sends again.
            return QuizSaveOutcome.VersionMismatch;
        }

        return outcome;
    }

    /// <summary>Deletes the sessions that were last updated before <paramref name="cutoff"/>, of one quiz or of all. Returns the count.</summary>
    public async Task<int> DeleteSessionsAsync(DateTimeOffset cutoff, string? quizKey, CancellationToken cancellationToken)
    {
        var count = 0;
        await RunAsync(async (context, ct) =>
        {
            var sessions = context.QuizSessions.Where(s => s.UpdatedAt < cutoff);
            if (quizKey is not null)
            {
                sessions = sessions.Where(s => context.Quizzes.Any(q => q.Id == s.QuizId && q.Key == quizKey));
            }

            count = await sessions.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return count;
    }

    /// <summary>Deletes the session of one client of a quiz. Returns false when there is none.</summary>
    public async Task<bool> DeleteSessionAsync(string quizKey, Guid clientId, CancellationToken cancellationToken)
    {
        var count = 0;
        await RunAsync(async (context, ct) =>
        {
            count = await context.QuizSessions
                .Where(s => s.ClientId == clientId && context.Quizzes.Any(q => q.Id == s.QuizId && q.Key == quizKey))
                .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return count > 0;
    }

    private async Task RunAsync(Func<AdminKitDbContext, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.ExecuteAsync(async ct =>
            {
                var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    await work(context, ct).ConfigureAwait(false);
                }

                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new QuizException(QuizError.Conflict, ["The quiz changed. Reload it and try again."]);
        }
        catch (DbUpdateException ex) when (AdminDbErrors.Classify(ex) == AdminDbError.Unique)
        {
            throw new QuizException(QuizError.Conflict, ["A quiz with this key already exists, or the quiz changed."]);
        }
    }

    private static async Task<AdminQuiz> LoadAsync(AdminKitDbContext context, Guid id, int expectedVersion, CancellationToken cancellationToken)
    {
        var quiz = await context.Quizzes.SingleOrDefaultAsync(q => q.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw new QuizException(QuizError.NotFound, ["The quiz does not exist."]);
        return quiz.Version == expectedVersion
            ? quiz
            : throw new QuizException(QuizError.Conflict, ["The quiz changed. Reload it and try again."]);
    }

    private static async Task<IReadOnlyList<QuizStep>> ReadStepsAsync(AdminKitDbContext context, Guid id, CancellationToken cancellationToken)
    {
        var rows = await context.QuizSteps.AsNoTracking().Where(s => s.QuizId == id).OrderBy(s => s.Position).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r =>
        {
            var payload = QuizJson.Read<QuizStepPayload>(r.Payload);
            return new QuizStep(r.Type, r.FieldKey, r.Title, payload.Text, r.BackgroundImageUrl, payload.Options, payload.Slider);
        })];
    }

    private void Touch(AdminQuiz quiz, string actor)
    {
        quiz.UpdatedAt = time.GetUtcNow();
        quiz.UpdatedBy = actor;
        quiz.Version++;
    }

    private static QuizSummary Summary(AdminQuiz q) => new(q.Id, q.Key, q.Title, q.State, q.PublishedVersion, q.Version, q.UpdatedAt, q.LastVersion);

    private static void Throw(List<string> problems)
    {
        if (problems.Count > 0)
        {
            throw new QuizException(QuizError.Invalid, problems);
        }
    }
}
