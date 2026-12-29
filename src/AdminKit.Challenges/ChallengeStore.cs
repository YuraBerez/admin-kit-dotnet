using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Challenges;

/// <summary>The kind of a challenge error.</summary>
internal enum ChallengeError
{
    /// <summary>The input breaks a rule of <see cref="ChallengeValidator"/>.</summary>
    Invalid,

    /// <summary>The program does not exist.</summary>
    NotFound,

    /// <summary>Another change came first (the version differs) or the key exists.</summary>
    Conflict,
}

/// <summary>A refused change of a program.</summary>
internal sealed class ChallengeException(ChallengeError kind, IReadOnlyList<string> problems)
    : Exception(string.Join(" ", problems))
{
    public ChallengeError Kind { get; } = kind;

    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>The operations that the admin service needs from the storage of the programs.</summary>
internal interface IChallengeStore
{
    /// <summary>All programs, by title.</summary>
    Task<IReadOnlyList<ChallengeSummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>The program with its draft days, or null.</summary>
    Task<ChallengeDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Creates an empty draft program.</summary>
    Task<ChallengeSummary> CreateAsync(string key, string title, string defaultLocale, string actor, CancellationToken cancellationToken);

    /// <summary>Replaces the title and the draft days.</summary>
    Task<ChallengeSummary> SaveDraftAsync(Guid id, int expectedVersion, string title, IReadOnlyList<ChallengeDay> days, string actor, CancellationToken cancellationToken);

    /// <summary>Makes a snapshot of the draft and makes it the live version.</summary>
    Task<ChallengeSummary> PublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken);

    /// <summary>Stops serving the live snapshot.</summary>
    Task<ChallengeSummary> UnpublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken);

    /// <summary>Deletes a program that was never published.</summary>
    Task DeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken);
}

/// <summary>
/// The storage of the programs (ADR-0023): the draft, the publish lifecycle and the snapshots. Each
/// change runs in one unit of work and checks the version of the program that the caller read, so two
/// admins cannot overwrite each other. The admin service writes the audit entry.
/// </summary>
internal sealed class ChallengeStore(AdminUnitOfWork unitOfWork, AdminDbContextFactory contexts, TimeProvider time, ChallengeOptions options) : IChallengeStore, IChallengeDeliveryStore
{
    /// <summary>All programs, by title.</summary>
    public async Task<IReadOnlyList<ChallengeSummary>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.ChallengePrograms.AsNoTracking().OrderBy(p => p.Title).ThenBy(p => p.Key).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(Summary)];
    }

    /// <summary>The program with its draft days, or null.</summary>
    public async Task<ChallengeDraft?> GetDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var program = await context.ChallengePrograms.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellationToken).ConfigureAwait(false);
        if (program is null)
        {
            return null;
        }

        return new ChallengeDraft(Summary(program), await ReadDaysAsync(context, id, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The live snapshot of the program with <paramref name="key"/>, or null when it is not published.</summary>
    public async Task<ChallengeSnapshot?> GetPublishedAsync(string key, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var content = await (
            from program in context.ChallengePrograms.AsNoTracking()
            join snapshot in context.ChallengeSnapshots.AsNoTracking() on new { program.Id, Version = program.PublishedVersion!.Value } equals new { Id = snapshot.ProgramId, snapshot.Version }
            where program.Key == key && program.State == AdminChallengeProgram.PublishedState
            select snapshot.Content).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return content is null ? null : ChallengeJson.ReadSnapshot(content);
    }

    /// <summary>The live snapshots, by key.</summary>
    public async Task<IReadOnlyList<ChallengePublishedInfo>> ListPublishedAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        var contents = await (
            from program in context.ChallengePrograms.AsNoTracking()
            join snapshot in context.ChallengeSnapshots.AsNoTracking() on new { program.Id, Version = program.PublishedVersion!.Value } equals new { Id = snapshot.ProgramId, snapshot.Version }
            where program.State == AdminChallengeProgram.PublishedState
            orderby program.Key
            select snapshot.Content).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. contents.Select(ChallengeJson.ReadSnapshot).Select(s => new ChallengePublishedInfo(s.ProgramKey, s.Title, s.Version, s.DefaultLocale, s.Days.Count))];
    }

    /// <summary>Creates an empty draft program.</summary>
    /// <exception cref="ChallengeException">The key, the title or the locale is invalid, or the key exists.</exception>
    public async Task<ChallengeSummary> CreateAsync(string key, string title, string defaultLocale, string actor, CancellationToken cancellationToken)
    {
        defaultLocale = defaultLocale is null ? null! : ChallengeValidator.NormalizeLocale(defaultLocale);
        var problems = ChallengeValidator.ValidateHeader(key, title, defaultLocale, checkKey: true);
        if (defaultLocale is null)
        {
            problems.Add("The default locale is required.");
        }

        Throw(problems);
        var now = time.GetUtcNow();
        var row = new AdminChallengeProgram
        {
            Id = Guid.CreateVersion7(),
            Key = key,
            Title = title.Trim(),
            DefaultLocale = defaultLocale!,
            State = AdminChallengeProgram.DraftState,
            CreatedAt = now,
            UpdatedAt = now,
            UpdatedBy = actor,
            Version = 1,
        };
        await RunAsync(async (context, ct) =>
        {
            context.ChallengePrograms.Add(row);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return Summary(row);
    }

    /// <summary>Replaces the title and the draft days. A published program keeps serving its snapshot.</summary>
    /// <exception cref="ChallengeException">Invalid input, a missing program or a changed version.</exception>
    public async Task<ChallengeSummary> SaveDraftAsync(Guid id, int expectedVersion, string title, IReadOnlyList<ChallengeDay> days, string actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(days);
        days = ChallengeValidator.NormalizeDays(days);
        ChallengeSummary? result = null;
        await RunAsync(async (context, ct) =>
        {
            var program = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            var problems = ChallengeValidator.ValidateHeader(null, title, null, checkKey: false);
            problems.AddRange(ChallengeValidator.ValidateDays(days, program.DefaultLocale));
            Throw(problems);
            await context.ChallengeDays.Where(d => d.ProgramId == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            context.ChallengeDays.AddRange(days.Select((d, i) => new AdminChallengeDay
            {
                Id = Guid.CreateVersion7(),
                ProgramId = id,
                Position = i,
                ArtKey = d.ArtKey,
                Payload = ChallengeJson.Write(new ChallengeDayPayload(d.Lesson, d.MicroAction, d.Cheer)),
            }));
            Touch(program, actor);
            program.Title = title.Trim();
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            result = Summary(program);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    /// <summary>
    /// Makes a snapshot of the draft and makes it the live version (the next version number). The snapshot
    /// never changes after this call.
    /// </summary>
    /// <exception cref="ChallengeException">The draft is empty or invalid, the program is missing, or the version changed.</exception>
    public async Task<ChallengeSummary> PublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
    {
        ChallengeSummary? result = null;
        await RunAsync(async (context, ct) =>
        {
            var program = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            var days = await ReadDaysAsync(context, id, ct).ConfigureAwait(false);
            var problems = ChallengeValidator.ValidateHeader(program.Key, program.Title, program.DefaultLocale, checkKey: true);
            problems.AddRange(ChallengeValidator.ValidateDays(days, program.DefaultLocale));
            if (days.Count == 0)
            {
                problems.Add("A program needs at least one day to be published.");
            }

            Throw(problems);
            var version = program.LastVersion + 1;
            var now = time.GetUtcNow();
            context.ChallengeSnapshots.Add(new AdminChallengeSnapshot
            {
                Id = Guid.CreateVersion7(),
                ProgramId = id,
                Version = version,
                Content = ChallengeJson.Write(new ChallengeSnapshot(ChallengeSnapshot.CurrentSchemaVersion, program.Key, program.Title, program.DefaultLocale, version, ChallengeValidator.WithFallback(days, program.DefaultLocale, options.Normalized()))),
                PublishedAt = now,
                PublishedBy = actor,
            });
            program.LastVersion = version;
            program.PublishedVersion = version;
            program.State = AdminChallengeProgram.PublishedState;
            Touch(program, actor);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            result = Summary(program);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    /// <summary>Stops serving the live snapshot. The snapshots stay.</summary>
    /// <exception cref="ChallengeException">The program is missing or the version changed.</exception>
    public async Task<ChallengeSummary> UnpublishAsync(Guid id, int expectedVersion, string actor, CancellationToken cancellationToken)
    {
        ChallengeSummary? result = null;
        await RunAsync(async (context, ct) =>
        {
            var program = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            program.State = AdminChallengeProgram.DraftState;
            program.PublishedVersion = null;
            Touch(program, actor);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            result = Summary(program);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    /// <summary>
    /// Deletes a program that was never published, with its draft days. A program that is or ever was published
    /// keeps its snapshots, so it cannot be deleted (unpublish it instead).
    /// </summary>
    /// <exception cref="ChallengeException">The program is missing, the version changed, or the program was published.</exception>
    public Task DeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken) =>
        RunAsync(async (context, ct) =>
        {
            var program = await LoadAsync(context, id, expectedVersion, ct).ConfigureAwait(false);
            if (program.LastVersion > 0 || program.State == AdminChallengeProgram.PublishedState)
            {
                throw new ChallengeException(ChallengeError.Conflict, ["A program that was published cannot be deleted: its snapshots are kept. Unpublish it instead."]);
            }

            context.ChallengePrograms.Remove(program);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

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
            throw new ChallengeException(ChallengeError.Conflict, ["The program changed. Reload it and try again."]);
        }
        catch (DbUpdateException ex) when (AdminDbErrors.Classify(ex) == AdminDbError.Unique)
        {
            throw new ChallengeException(ChallengeError.Conflict, ["A program with this key already exists, or the program changed."]);
        }
    }

    private static async Task<AdminChallengeProgram> LoadAsync(AdminKitDbContext context, Guid id, int expectedVersion, CancellationToken cancellationToken)
    {
        var program = await context.ChallengePrograms.SingleOrDefaultAsync(p => p.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw new ChallengeException(ChallengeError.NotFound, ["The program does not exist."]);
        return program.Version == expectedVersion
            ? program
            : throw new ChallengeException(ChallengeError.Conflict, ["The program changed. Reload it and try again."]);
    }

    private static async Task<IReadOnlyList<ChallengeDay>> ReadDaysAsync(AdminKitDbContext context, Guid id, CancellationToken cancellationToken)
    {
        var rows = await context.ChallengeDays.AsNoTracking().Where(d => d.ProgramId == id).OrderBy(d => d.Position).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r =>
        {
            var payload = ChallengeJson.Read<ChallengeDayPayload>(r.Payload);
            return new ChallengeDay(payload.Lesson, payload.MicroAction, payload.Cheer, r.ArtKey);
        })];
    }

    private void Touch(AdminChallengeProgram program, string actor)
    {
        program.UpdatedAt = time.GetUtcNow();
        program.UpdatedBy = actor;
        program.Version++;
    }

    private static ChallengeSummary Summary(AdminChallengeProgram p) => new(p.Id, p.Key, p.Title, p.DefaultLocale, p.State, p.PublishedVersion, p.Version, p.UpdatedAt, p.LastVersion);

    private static void Throw(List<string> problems)
    {
        if (problems.Count > 0)
        {
            throw new ChallengeException(ChallengeError.Invalid, problems);
        }
    }
}
