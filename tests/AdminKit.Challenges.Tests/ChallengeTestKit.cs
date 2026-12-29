using AdminKit.Data;

namespace AdminKit.Challenges.Tests;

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
        throw new NotSupportedException("The challenges module writes only around a call.");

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
internal sealed class MemoryChallengeStore : IChallengeStore
{
    private readonly Dictionary<Guid, Row> _rows = [];

    public List<(Guid ProgramId, int Version, ChallengeSnapshot Snapshot)> Snapshots { get; } = [];

    /// <summary>Another admin changes the program before the next call of this admin (the next change sees a newer version).</summary>
    public bool ChangeUnderneath { get; set; }

    /// <summary>The actor of each change that came through the service, as <c>action:actor</c>.</summary>
    public List<string> Actors { get; } = [];

    public Exception? FailNext { get; set; }

    /// <summary>The options of the module; the locales get the fallback text on publish.</summary>
    public ChallengeOptions Options { get; } = new();

    public ChallengeSummary Seed(string key, string title, params ChallengeDay[] days) => Seed(key, title, "en", days);

    public ChallengeSummary Seed(string key, string title, string locale, params ChallengeDay[] days)
    {
        var row = new Row(Guid.NewGuid(), key, title, locale) { Days = [.. days] };
        _rows[row.Id] = row;
        return row.Summary();
    }

    /// <summary>The programs now, by title.</summary>
    public IReadOnlyList<ChallengeSummary> All => [.. _rows.Values.OrderBy(r => r.Title).Select(r => r.Summary())];

    /// <summary>Publishes the saved draft as another admin would (no page involved).</summary>
    public ChallengeSummary Publish(ChallengeSummary program) => PublishAsync(program.Id, _rows[program.Id].Version, "other", default).GetAwaiter().GetResult();

    /// <summary>Unpublishes the program as another admin would.</summary>
    public ChallengeSummary Unpublish(ChallengeSummary program) => UnpublishAsync(program.Id, _rows[program.Id].Version, "other", default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<ChallengeSummary>> ListAsync(CancellationToken cancellationToken)
    {
        Fail();
        return Task.FromResult<IReadOnlyList<ChallengeSummary>>([.. _rows.Values.OrderBy(r => r.Title).Select(r => r.Summary())]);
    }

    public Task<ChallengeDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        Fail();
        return Task.FromResult(_rows.TryGetValue(id, out var row) ? new ChallengeDraft(row.Summary(), [.. row.Days]) : null);
    }

    public Task<ChallengeSummary> CreateAsync(string key, string title, string defaultLocale, string actor, CancellationToken cancellationToken)
    {
        Actors.Add("create:" + actor);
        Fail();
        defaultLocale = defaultLocale is null ? null! : ChallengeValidator.NormalizeLocale(defaultLocale);
        Throw(ChallengeValidator.ValidateHeader(key, title, defaultLocale, checkKey: true));
        if (_rows.Values.Any(r => r.Key == key))
        {
            throw new ChallengeException(ChallengeError.Conflict, ["A program with this key already exists, or the program changed."]);
        }

        return Task.FromResult(Seed(key, title.Trim(), defaultLocale));
    }

    public Task<ChallengeSummary> SaveDraftAsync(Guid id, int expectedVersion, string title, IReadOnlyList<ChallengeDay> days, string actor, CancellationToken cancellationToken)
    {
        Actors.Add("save:" + actor);
        Fail();
        days = ChallengeValidator.NormalizeDays(days);
        var row = Load(id, expectedVersion);
        var problems = ChallengeValidator.ValidateHeader(null, title, null, checkKey: false);
        problems.AddRange(ChallengeValidator.ValidateDays(days, row.Locale));
        Throw(problems);
        row.Title = title.Trim();
        row.Days = [.. days];
        row.Version++;
        return Task.FromResult(row.Summary());
    }

    public Task<ChallengeSummary> PublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
    {
        Actors.Add("publish:" + actor);
        Fail();
        var row = Load(id, expectedVersion);
        var problems = ChallengeValidator.ValidateDays(row.Days, row.Locale);
        if (row.Days.Count == 0)
        {
            problems.Add("A program needs at least one day to be published.");
        }

        Throw(problems);
        row.LastVersion++;
        row.PublishedVersion = row.LastVersion;
        row.Version++;
        Snapshots.Add((id, row.LastVersion, new ChallengeSnapshot(ChallengeSnapshot.CurrentSchemaVersion, row.Key, row.Title, row.Locale, row.LastVersion, ChallengeValidator.WithFallback(row.Days, row.Locale, Options.Normalized()))));
        return Task.FromResult(row.Summary());
    }

    public Task<ChallengeSummary> UnpublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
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
            throw new ChallengeException(ChallengeError.Conflict, ["A program that was published cannot be deleted: its snapshots are kept. Unpublish it instead."]);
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
        var row = _rows.GetValueOrDefault(id) ?? throw new ChallengeException(ChallengeError.NotFound, ["The program does not exist."]);
        if (ChangeUnderneath)
        {
            ChangeUnderneath = false;
            row.Version++;
        }

        return row.Version == expectedVersion ? row : throw new ChallengeException(ChallengeError.Conflict, ["The program changed. Reload it and try again."]);
    }

    private static void Throw(List<string> problems)
    {
        if (problems.Count > 0)
        {
            throw new ChallengeException(ChallengeError.Invalid, problems);
        }
    }

    private sealed class Row(Guid id, string key, string title, string locale)
    {
        public Guid Id { get; } = id;

        public string Key { get; } = key;

        public string Locale { get; } = locale;

        public string Title { get; set; } = title;

        public List<ChallengeDay> Days { get; set; } = [];

        public int Version { get; set; } = 1;

        public int LastVersion { get; set; }

        public int? PublishedVersion { get; set; }

        public ChallengeSummary Summary() =>
            new(Id, Key, Title, Locale, PublishedVersion is null ? AdminChallengeProgram.DraftState : AdminChallengeProgram.PublishedState, PublishedVersion, Version, DateTimeOffset.UnixEpoch, LastVersion);
    }
}
