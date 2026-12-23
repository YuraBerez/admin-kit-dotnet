using AdminKit.Data;

namespace AdminKit.Quiz.Tests;

/// <summary>An authorization for the pages: the granted permission names.</summary>
internal sealed class FakeAuthorization(params string[] granted) : IAdminAuthorization
{
    public HashSet<string> Granted { get; } = [.. granted];

    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        Task.FromResult(Granted.Contains(permission));

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        Granted.Contains(permission)
            ? Task.CompletedTask
            : Task.FromException(new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission));
}

/// <summary>The admin context with a fixed actor.</summary>
internal sealed class FakeAdminContext : IAdminContext
{
    public AdminActor Actor { get; } = new("admin-1", "Admin One", AdminActorKind.Admin);

    public bool IsMfaSession => true;

    public System.Net.IPAddress? RemoteIp => null;

    public string CorrelationId => "test";
}

/// <summary>An audit log that keeps the entries and the outcome of each call.</summary>
internal sealed class FakeAuditLog : IAdminAuditLog
{
    public List<(AdminAuditEntry Entry, AdminAuditOutcome Outcome)> Entries { get; } = [];

    public Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The quiz module writes only around a call.");

    public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
        WriteAroundAsync(entry, operation, _ => AdminAuditResult.Succeeded(), cancellationToken);

    public async Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, Func<T, AdminAuditResult> result, CancellationToken cancellationToken = default)
    {
        Entries.Add((entry, AdminAuditOutcome.Attempted));
        T value;
        try
        {
            value = await operation(cancellationToken);
        }
        catch
        {
            Entries.Add((entry, AdminAuditOutcome.Failed));
            throw;
        }

        Entries.Add((entry, result(value).Outcome));
        return value;
    }
}

/// <summary>
/// The store in memory with the rules of the real one: the validators, the version check of each change,
/// unique keys, the snapshot on publish and the delete rule. It keeps every snapshot, so a test can see
/// that a draft edit never touches one.
/// </summary>
internal sealed class MemoryQuizStore : IQuizStore
{
    private readonly Dictionary<Guid, Row> _rows = [];

    public List<(Guid QuizId, int Version, QuizSnapshot Snapshot)> Snapshots { get; } = [];

    /// <summary>Another admin changes the quiz before the next call of this admin (the next change sees a newer version).</summary>
    public bool ChangeUnderneath { get; set; }

    /// <summary>The actor of each change that came through the service, as <c>action:actor</c>.</summary>
    public List<string> Actors { get; } = [];

    public Exception? FailNext { get; set; }

    public QuizSummary Seed(string key, string title, params QuizStep[] steps)
    {
        var row = new Row(Guid.NewGuid(), key, title) { Steps = [.. steps] };
        _rows[row.Id] = row;
        return row.Summary();
    }

    /// <summary>The quizzes now, by title.</summary>
    public IReadOnlyList<QuizSummary> All => [.. _rows.Values.OrderBy(r => r.Title).Select(r => r.Summary())];

    /// <summary>Publishes the saved draft as another admin would (no page involved).</summary>
    public QuizSummary Publish(QuizSummary quiz) => PublishAsync(quiz.Id, _rows[quiz.Id].Version, "other", default).GetAwaiter().GetResult();

    /// <summary>Unpublishes the quiz as another admin would.</summary>
    public QuizSummary Unpublish(QuizSummary quiz) => UnpublishAsync(quiz.Id, _rows[quiz.Id].Version, "other", default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<QuizSummary>> ListAsync(CancellationToken cancellationToken)
    {
        Fail();
        return Task.FromResult<IReadOnlyList<QuizSummary>>([.. _rows.Values.OrderBy(r => r.Title).Select(r => r.Summary())]);
    }

    public Task<QuizDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        Fail();
        return Task.FromResult(_rows.TryGetValue(id, out var row) ? new QuizDraft(row.Summary(), [.. row.Steps]) : null);
    }

    public Task<QuizSummary> CreateAsync(string key, string title, string actor, CancellationToken cancellationToken)
    {
        Actors.Add("create:" + actor);
        Fail();
        Throw(QuizValidator.ValidateHeader(key, title, checkKey: true));
        if (_rows.Values.Any(r => r.Key == key))
        {
            throw new QuizException(QuizError.Conflict, ["A quiz with this key already exists, or the quiz changed."]);
        }

        return Task.FromResult(Seed(key, title.Trim()));
    }

    public Task<QuizSummary> SaveDraftAsync(Guid id, int expectedVersion, string title, IReadOnlyList<QuizStep> steps, string actor, CancellationToken cancellationToken)
    {
        Actors.Add("save:" + actor);
        Fail();
        var problems = QuizValidator.ValidateHeader(null, title, checkKey: false);
        problems.AddRange(QuizValidator.ValidateSteps(steps));
        Throw(problems);
        var row = Load(id, expectedVersion);
        row.Title = title.Trim();
        row.Steps = [.. steps];
        row.Version++;
        return Task.FromResult(row.Summary());
    }

    public Task<QuizSummary> PublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
    {
        Actors.Add("publish:" + actor);
        Fail();
        var row = Load(id, expectedVersion);
        var problems = QuizValidator.ValidateSteps(row.Steps);
        if (row.Steps.Count == 0)
        {
            problems.Add("A quiz needs at least one step to be published.");
        }

        Throw(problems);
        row.LastVersion++;
        row.PublishedVersion = row.LastVersion;
        row.Version++;
        Snapshots.Add((id, row.LastVersion, new QuizSnapshot(QuizSnapshot.CurrentSchemaVersion, row.Key, row.Title, row.LastVersion, [.. row.Steps])));
        return Task.FromResult(row.Summary());
    }

    public Task<QuizSummary> UnpublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
    {
        Actors.Add("unpublish:" + actor);
        Fail();
        var row = Load(id, expectedVersion);
        row.PublishedVersion = null;
        row.Version++;
        return Task.FromResult(row.Summary());
    }

    public Task DeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken)
    {
        Fail();
        var row = Load(id, expectedVersion);
        if (row.LastVersion > 0)
        {
            throw new QuizException(QuizError.Conflict, ["A quiz that was published cannot be deleted: its snapshots and answers are kept. Unpublish it instead."]);
        }

        _rows.Remove(id);
        return Task.CompletedTask;
    }

    private void Fail()
    {
        if (FailNext is { } failure)
        {
            FailNext = null;
            throw failure;
        }
    }

    private Row Load(Guid id, int expectedVersion)
    {
        var row = _rows.GetValueOrDefault(id) ?? throw new QuizException(QuizError.NotFound, ["The quiz does not exist."]);
        if (ChangeUnderneath)
        {
            ChangeUnderneath = false;
            row.Version++;
        }

        return row.Version == expectedVersion ? row : throw new QuizException(QuizError.Conflict, ["The quiz changed. Reload it and try again."]);
    }

    private static void Throw(List<string> problems)
    {
        if (problems.Count > 0)
        {
            throw new QuizException(QuizError.Invalid, problems);
        }
    }

    private sealed class Row(Guid id, string key, string title)
    {
        public Guid Id { get; } = id;

        public string Key { get; } = key;

        public string Title { get; set; } = title;

        public List<QuizStep> Steps { get; set; } = [];

        public int Version { get; set; } = 1;

        public int LastVersion { get; set; }

        public int? PublishedVersion { get; set; }

        public QuizSummary Summary() =>
            new(Id, Key, Title, PublishedVersion is null ? AdminQuiz.DraftState : AdminQuiz.PublishedState, PublishedVersion, Version, DateTimeOffset.UnixEpoch, LastVersion);
    }
}
