using AdminKit.Data;
using AdminKit.Quiz;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>The quiz tables and the store on one provider (ADR-0021): checks, the lifecycle, versions, sessions and the cascade.</summary>
public abstract class QuizSuite(IAdminDatabase database)
{
    private const string Actor = "system:test";

    private static readonly QuizStep[] AllTypes =
    [
        new(AdminQuizStep.InfoType, null, "Welcome", "Some text ☕ Ж", "https://example.com/bg.png"),
        new(AdminQuizStep.SingleType, "plan", "Plan?", Options: [new("free", "Free"), new("pro", "Pro é")]),
        new(AdminQuizStep.MultiType, "topics", "Topics?", "Pick any", "/static/t.jpg", [new("a", "A"), new("b", "B"), new("c", "C")]),
        new(AdminQuizStep.SliderType, "level", "Level?", Slider: new QuizSlider(0, 10, 5, "Low", "High")),
        new(AdminQuizStep.InfoType, null, "Thanks", "Bye"),
    ];

    [Fact]
    public async Task Table_checks_refuse_a_wrong_state_step_or_JSON()
    {
        using var host = await QuizHostAsync();
        var quiz = await host.Get<QuizStore>().CreateAsync("checks", "Checks", Actor, CancellationToken.None);

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.Quizzes.Add(NewQuiz("bad-state", state: "other"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.Quizzes.Add(NewQuiz("draft-version", publishedVersion: 1))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.Quizzes.Add(NewQuiz("published-none", state: AdminQuiz.PublishedState))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSteps.Add(NewStep(quiz.Id, "matrix", "k"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSteps.Add(NewStep(quiz.Id, "info", "k"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSteps.Add(NewStep(quiz.Id, "single", null))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSteps.Add(NewStep(quiz.Id, "single", "k", "not json"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSteps.Add(NewStep(Guid.NewGuid(), "info", null))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSnapshots.Add(NewSnapshot(quiz.Id, 1, "not json"))));
        await SaveAsync(host, c => c.QuizSteps.Add(NewStep(quiz.Id, "single", "k")));
    }

    [Fact]
    public async Task A_field_key_is_unique_in_a_quiz_but_info_steps_without_one_can_repeat()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var first = await store.CreateAsync("one", "One", Actor, CancellationToken.None);
        var second = await store.CreateAsync("two", "Two", Actor, CancellationToken.None);

        await SaveAsync(host, c => c.QuizSteps.AddRange(NewStep(first.Id, "info", null), NewStep(first.Id, "info", null), NewStep(first.Id, "single", "k"), NewStep(second.Id, "single", "k")));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSteps.Add(NewStep(first.Id, "slider", "k"))));
    }

    [Fact]
    public async Task Create_and_list_keep_the_key_and_refuse_a_second_quiz_with_the_same_key()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();

        var created = await store.CreateAsync("onboarding", "  Onboarding  ", Actor, CancellationToken.None);
        await store.CreateAsync("a-first", "A first", Actor, CancellationToken.None);
        var duplicate = await Assert.ThrowsAsync<QuizException>(() => store.CreateAsync("onboarding", "Again", Actor, CancellationToken.None));
        var invalid = await Assert.ThrowsAsync<QuizException>(() => store.CreateAsync("Bad Key", "Title", Actor, CancellationToken.None));

        Assert.Equal(("onboarding", "Onboarding", "draft", null, 1), (created.Key, created.Title, created.State, created.PublishedVersion, created.Version));
        Assert.Equal(QuizError.Conflict, duplicate.Kind);
        Assert.Equal(QuizError.Invalid, invalid.Kind);
        Assert.Equal(["A first", "Onboarding"], (await store.ListAsync(CancellationToken.None)).Select(q => q.Title));
    }

    [Fact]
    public async Task A_saved_draft_keeps_the_order_the_payloads_and_the_unicode_text()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("all-types", "All types", Actor, CancellationToken.None);

        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "All types 2", AllTypes, Actor, CancellationToken.None);
        var draft = await store.GetDraftAsync(quiz.Id, CancellationToken.None);

        Assert.Equal(2, saved.Version);
        Assert.Equal("All types 2", draft!.Quiz.Title);
        Assert.Equal(AllTypes.Select(Describe), draft.Steps.Select(Describe));
        Assert.Equal("Pro é", draft.Steps[1].Options![1].Label);
        Assert.Equal(new QuizSlider(0, 10, 5, "Low", "High"), draft.Steps[3].Slider);
        Assert.Null(await store.GetDraftAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task A_second_save_replaces_the_steps_also_with_the_same_field_keys()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("replace", "Replace", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "Replace", AllTypes, Actor, CancellationToken.None);

        await store.SaveDraftAsync(quiz.Id, saved.Version, "Replace", [AllTypes[3], AllTypes[1]], Actor, CancellationToken.None);

        var draft = await store.GetDraftAsync(quiz.Id, CancellationToken.None);
        Assert.Equal(["level", "plan"], draft!.Steps.Select(s => s.FieldKey));
    }

    [Fact]
    public async Task A_save_with_an_old_version_or_for_a_missing_quiz_or_with_invalid_steps_changes_nothing()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("refuse", "Refuse", Actor, CancellationToken.None);
        await store.SaveDraftAsync(quiz.Id, quiz.Version, "Refuse", [AllTypes[0]], Actor, CancellationToken.None);

        var stale = await Assert.ThrowsAsync<QuizException>(() => store.SaveDraftAsync(quiz.Id, quiz.Version, "Refuse", AllTypes, Actor, CancellationToken.None));
        var missing = await Assert.ThrowsAsync<QuizException>(() => store.SaveDraftAsync(Guid.NewGuid(), 1, "Refuse", AllTypes, Actor, CancellationToken.None));
        var invalid = await Assert.ThrowsAsync<QuizException>(() => store.SaveDraftAsync(quiz.Id, 2, "Refuse", [new QuizStep("matrix", "k", "T")], Actor, CancellationToken.None));

        Assert.Equal((QuizError.Conflict, QuizError.NotFound, QuizError.Invalid), (stale.Kind, missing.Kind, invalid.Kind));
        Assert.Single((await store.GetDraftAsync(quiz.Id, CancellationToken.None))!.Steps);
    }

    [Fact]
    public async Task Publish_makes_a_snapshot_that_later_edits_do_not_change_and_a_republish_makes_the_next_version()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("lifecycle", "Lifecycle", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "Lifecycle", AllTypes, Actor, CancellationToken.None);
        Assert.Null(await store.GetPublishedAsync("lifecycle", CancellationToken.None));

        var published = await store.PublishAsync(quiz.Id, saved.Version, Actor, CancellationToken.None);
        var (id1, live1) = (await store.GetPublishedAsync("lifecycle", CancellationToken.None))!.Value;
        var edited = await store.SaveDraftAsync(quiz.Id, published.Version, "Lifecycle v2", [AllTypes[0]], Actor, CancellationToken.None);
        var (_, stillLive) = (await store.GetPublishedAsync("lifecycle", CancellationToken.None))!.Value;
        var republished = await store.PublishAsync(quiz.Id, edited.Version, Actor, CancellationToken.None);
        var (id2, live2) = (await store.GetPublishedAsync("lifecycle", CancellationToken.None))!.Value;

        Assert.Equal(("published", 1), (published.State, published.PublishedVersion));
        Assert.Equal(("Lifecycle", 1, 1), (live1.Title, live1.Version, live1.SchemaVersion));
        Assert.Equal(AllTypes.Select(Describe), live1.Steps.Select(Describe));
        Assert.Equal(live1.Steps.Count, stillLive.Steps.Count);
        Assert.Equal(("published", 2), (republished.State, republished.PublishedVersion));
        Assert.Equal(("Lifecycle v2", 2, 1), (live2.Title, live2.Version, live2.Steps.Count));
        Assert.NotEqual(id1, id2);
        Assert.Equal(5, (await store.GetSnapshotAsync(id1, CancellationToken.None))!.Steps.Count);
        Assert.Null(await store.GetSnapshotAsync(Guid.NewGuid(), CancellationToken.None));
        await using var context = await host.ContextAsync();
        Assert.Equal([1, 2], await context.QuizSnapshots.OrderBy(s => s.Version).Select(s => s.Version).ToListAsync());
    }

    [Fact]
    public async Task Unpublish_stops_serving_but_keeps_the_snapshots_and_the_next_publish_continues_the_numbers()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("unpublish", "Unpublish", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "Unpublish", AllTypes, Actor, CancellationToken.None);
        var published = await store.PublishAsync(quiz.Id, saved.Version, Actor, CancellationToken.None);

        var unpublished = await store.UnpublishAsync(quiz.Id, published.Version, Actor, CancellationToken.None);
        var again = await store.PublishAsync(quiz.Id, unpublished.Version, Actor, CancellationToken.None);

        Assert.Equal(("draft", null), (unpublished.State, unpublished.PublishedVersion));
        Assert.Equal(2, again.PublishedVersion);
        await using var context = await host.ContextAsync();
        Assert.Equal(2, await context.QuizSnapshots.CountAsync(s => s.QuizId == quiz.Id));
        var third = await store.UnpublishAsync(quiz.Id, again.Version, Actor, CancellationToken.None);
        Assert.Null(await store.GetPublishedAsync("unpublish", CancellationToken.None));
        Assert.Equal(("draft", null), (third.State, third.PublishedVersion));
    }

    [Fact]
    public async Task Publish_refuses_an_empty_draft_a_missing_quiz_and_an_old_version()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("empty", "Empty", Actor, CancellationToken.None);

        var empty = await Assert.ThrowsAsync<QuizException>(() => store.PublishAsync(quiz.Id, quiz.Version, Actor, CancellationToken.None));
        var missing = await Assert.ThrowsAsync<QuizException>(() => store.PublishAsync(Guid.NewGuid(), 1, Actor, CancellationToken.None));
        var stale = await Assert.ThrowsAsync<QuizException>(() => store.UnpublishAsync(quiz.Id, 99, Actor, CancellationToken.None));

        Assert.Equal((QuizError.Invalid, QuizError.NotFound, QuizError.Conflict), (empty.Kind, missing.Kind, stale.Kind));
        await using var context = await host.ContextAsync();
        Assert.False(await context.QuizSnapshots.AnyAsync());
    }

    [Fact]
    public async Task Two_publishes_that_read_the_same_version_cannot_both_win()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("race", "Race", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "Race", AllTypes, Actor, CancellationToken.None);

        var results = await Task.WhenAll(Run(), Run());

        Assert.Equal(1, results.Count(r => r is null));
        Assert.Equal(QuizError.Conflict, results.Single(r => r is not null)!.Kind);
        await using var context = await host.ContextAsync();
        Assert.Equal([1], await context.QuizSnapshots.Select(s => s.Version).ToListAsync());

        async Task<QuizException?> Run()
        {
            try
            {
                await store.PublishAsync(quiz.Id, saved.Version, Actor, CancellationToken.None);
                return null;
            }
            catch (QuizException ex)
            {
                return ex;
            }
        }
    }

    [Fact]
    public async Task A_session_keeps_its_snapshot_and_its_answers_and_one_client_has_one_session_for_a_quiz()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("sessions", "Sessions", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "Sessions", AllTypes, Actor, CancellationToken.None);
        await store.PublishAsync(quiz.Id, saved.Version, Actor, CancellationToken.None);
        var (snapshotId, snapshot) = (await store.GetPublishedAsync("sessions", CancellationToken.None))!.Value;
        var client = Guid.NewGuid();
        const string Answers = """{"plan":"pro","topics":["a","c"],"level":5}""";
        Assert.Empty(QuizAnswerValidator.Validate(snapshot, Answers, requireComplete: true));

        await SaveAsync(host, c => c.QuizSessions.Add(NewSession(quiz.Id, snapshotId, client, Answers)));

        await using (var context = await host.ContextAsync())
        {
            var row = await context.QuizSessions.AsNoTracking().SingleAsync();
            Assert.Equal((client, snapshotId), (row.ClientId, row.SnapshotId));
            Assert.Null(row.CompletedAt);
            Assert.Contains("\"plan\"", row.Answers, StringComparison.Ordinal);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSessions.Add(NewSession(quiz.Id, snapshotId, client, "{}"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSessions.Add(NewSession(quiz.Id, snapshotId, Guid.NewGuid(), "not json"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.QuizSessions.Add(NewSession(quiz.Id, Guid.NewGuid(), Guid.NewGuid(), "{}"))));
        var other = await store.CreateAsync("sessions-two", "Two", Actor, CancellationToken.None);
        await SaveAsync(host, c => c.QuizSessions.Add(NewSession(other.Id, snapshotId, client, "{}")));
    }

    [Fact]
    public async Task The_save_refuses_a_snapshot_that_is_not_live_any_more()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync("stale", "Stale", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "Stale", AllTypes, Actor, CancellationToken.None);
        var published = await store.PublishAsync(quiz.Id, saved.Version, Actor, CancellationToken.None);
        var (oldSnapshot, _) = (await store.GetPublishedAsync("stale", CancellationToken.None))!.Value;
        var client = Guid.NewGuid();

        var unpublished = await store.UnpublishAsync(quiz.Id, published.Version, Actor, CancellationToken.None);
        var whileDraft = await store.SaveSessionAsync("stale", oldSnapshot, client, "{}", false, CancellationToken.None);
        var republished = await store.PublishAsync(quiz.Id, unpublished.Version, Actor, CancellationToken.None);
        var afterRepublish = await store.SaveSessionAsync("stale", oldSnapshot, client, "{}", false, CancellationToken.None);
        var missing = await store.SaveSessionAsync("nope", oldSnapshot, client, "{}", false, CancellationToken.None);
        var (newSnapshot, _) = (await store.GetPublishedAsync("stale", CancellationToken.None))!.Value;
        var live = await store.SaveSessionAsync("stale", newSnapshot, client, "{}", false, CancellationToken.None);

        Assert.Equal(2, republished.PublishedVersion);
        Assert.Equal(
            (QuizSaveOutcome.NotPublished, QuizSaveOutcome.VersionMismatch, QuizSaveOutcome.NotPublished, QuizSaveOutcome.Saved),
            (whileDraft, afterRepublish, missing, live));
        await using var context = await host.ContextAsync();
        Assert.Equal(newSnapshot, (await context.QuizSessions.AsNoTracking().SingleAsync()).SnapshotId);
    }

    [Fact]
    public async Task The_intake_stores_replaces_on_resubmit_follows_a_republish_and_the_retention_deletes()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var delivery = host.Get<QuizDelivery>();
        var quiz = await store.CreateAsync("intake", "Intake", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, "Intake", AllTypes, Actor, CancellationToken.None);
        var published = await store.PublishAsync(quiz.Id, saved.Version, Actor, CancellationToken.None);
        var document = await delivery.GetPublishedAsync("intake");
        var client = Guid.NewGuid();
        var first = System.Text.Json.JsonDocument.Parse("""{"plan":"free","topics":["a"],"level":0}""").RootElement;
        var second = System.Text.Json.JsonDocument.Parse("""{"plan":"pro","topics":["b","c"],"level":10}""").RootElement;

        var one = await delivery.SubmitAsync("intake", client, 1, first);
        var again = await delivery.SubmitAsync("intake", client, 1, second);
        var wrong = await delivery.SubmitAsync("intake", client, 2, second);
        var bad = await delivery.SubmitAsync("intake", Guid.NewGuid(), 1, System.Text.Json.JsonDocument.Parse("""{"plan":"gold"}""").RootElement);

        Assert.Equal(1, document!.Version);
        Assert.Equal(
            (QuizSubmitStatus.Accepted, QuizSubmitStatus.Accepted, QuizSubmitStatus.VersionMismatch, QuizSubmitStatus.Invalid),
            (one.Status, again.Status, wrong.Status, bad.Status));
        await using (var context = await host.ContextAsync())
        {
            var row = await context.QuizSessions.AsNoTracking().SingleAsync();
            Assert.Equal(client, row.ClientId);
            Assert.Contains("pro", row.Answers, StringComparison.Ordinal);
            Assert.DoesNotContain("free", row.Answers, StringComparison.Ordinal);
            Assert.NotNull(row.CompletedAt);
        }

        var republished = await store.PublishAsync(quiz.Id, published.Version, Actor, CancellationToken.None);
        var partial = await delivery.SubmitAsync("intake", client, 2, System.Text.Json.JsonDocument.Parse("""{"plan":"free"}""").RootElement, complete: false);
        var (latestSnapshotId, _) = (await store.GetPublishedAsync("intake", CancellationToken.None))!.Value;
        Assert.Equal((2, QuizSubmitStatus.Accepted), (republished.PublishedVersion, partial.Status));
        await using (var context = await host.ContextAsync())
        {
            var row = await context.QuizSessions.AsNoTracking().SingleAsync();
            Assert.Equal(latestSnapshotId, row.SnapshotId);
            Assert.Null(row.CompletedAt);
        }

        Assert.Equal(0, await delivery.DeleteSessionsOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-1), "intake"));
        Assert.Equal(0, await delivery.DeleteSessionsOlderThanAsync(DateTimeOffset.UtcNow.AddDays(1), "other"));
        Assert.Equal(1, await delivery.DeleteSessionsOlderThanAsync(DateTimeOffset.UtcNow.AddDays(1), "intake"));
        await delivery.SubmitAsync("intake", client, 2, System.Text.Json.JsonDocument.Parse("""{"plan":"free"}""").RootElement, complete: false);
        Assert.False(await delivery.DeleteSessionAsync("intake", Guid.NewGuid()));
        Assert.True(await delivery.DeleteSessionAsync("intake", client));
        await using var final = await host.ContextAsync();
        Assert.Empty(await final.QuizSessions.ToListAsync());
    }

    [Fact]
    public async Task Deleting_a_never_published_quiz_deletes_its_steps_and_nothing_else()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var (keep, keepSnapshot) = await PublishedWithSessionAsync(host, "keep");
        var gone = await store.CreateAsync("gone", "Gone", Actor, CancellationToken.None);
        var current = (await store.GetDraftAsync(gone.Id, CancellationToken.None))!.Quiz;

        await store.DeleteAsync(gone.Id, current.Version, CancellationToken.None);

        await using var context = await host.ContextAsync();
        Assert.Equal([keep.Id], await context.Quizzes.Select(q => q.Id).ToListAsync());
        Assert.Equal([keepSnapshot], await context.QuizSnapshots.Select(s => s.Id).ToListAsync());
        Assert.All(await context.QuizSteps.Select(s => s.QuizId).ToListAsync(), id => Assert.Equal(keep.Id, id));
        Assert.Equal(keep.Id, (await context.QuizSessions.SingleAsync()).QuizId);
        await Assert.ThrowsAsync<QuizException>(() => store.DeleteAsync(gone.Id, 1, CancellationToken.None));
    }

    [Fact]
    public async Task A_quiz_that_is_or_was_published_cannot_be_deleted()
    {
        using var host = await QuizHostAsync();
        var store = host.Get<QuizStore>();
        var (live, _) = await PublishedWithSessionAsync(host, "live");

        var live1 = (await store.GetDraftAsync(live.Id, CancellationToken.None))!.Quiz;
        var error = await Assert.ThrowsAsync<QuizException>(() => store.DeleteAsync(live.Id, live1.Version, CancellationToken.None));
        Assert.Equal(QuizError.Conflict, error.Kind);

        var unpublished = await store.UnpublishAsync(live.Id, live1.Version, Actor, CancellationToken.None);
        error = await Assert.ThrowsAsync<QuizException>(() => store.DeleteAsync(live.Id, unpublished.Version, CancellationToken.None));
        Assert.Equal(QuizError.Conflict, error.Kind);

        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.QuizSnapshots.CountAsync());
        Assert.Equal(1, await context.QuizSessions.CountAsync());
    }

    [Fact]
    public async Task A_snapshot_cannot_be_deleted_while_a_session_uses_it()
    {
        using var host = await QuizHostAsync();
        var (_, snapshotId) = await PublishedWithSessionAsync(host, "used");

        await Assert.ThrowsAsync<DbUpdateException>(() => host.InUnitAsync(async (c, ct) =>
        {
            c.QuizSnapshots.Remove(await c.QuizSnapshots.SingleAsync(s => s.Id == snapshotId, ct));
            return await c.SaveChangesAsync(ct);
        }));
    }

    private static string Describe(QuizStep s) =>
        string.Join('|', s.Type, s.FieldKey, s.Title, s.Text, s.BackgroundImageUrl, string.Join(',', s.Options?.Select(o => o.Key + "=" + o.Label) ?? []), s.Slider);

    private static async Task<(QuizSummary Quiz, Guid SnapshotId)> PublishedWithSessionAsync(DatabaseHost host, string key)
    {
        var store = host.Get<QuizStore>();
        var quiz = await store.CreateAsync(key, key, Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(quiz.Id, quiz.Version, key, AllTypes, Actor, CancellationToken.None);
        await store.PublishAsync(quiz.Id, saved.Version, Actor, CancellationToken.None);
        var (snapshotId, _) = (await store.GetPublishedAsync(key, CancellationToken.None))!.Value;
        await SaveAsync(host, c => c.QuizSessions.Add(NewSession(quiz.Id, snapshotId, Guid.NewGuid(), "{}")));
        return (quiz, snapshotId);
    }

    private static AdminQuiz NewQuiz(string key, string state = AdminQuiz.DraftState, int? publishedVersion = null) => new()
    {
        Id = Guid.NewGuid(),
        Key = key,
        Title = key,
        State = state,
        PublishedVersion = publishedVersion,
        UpdatedBy = Actor,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
        Version = 1,
    };

    private static AdminQuizStep NewStep(Guid quizId, string type, string? fieldKey, string payload = "{}") => new()
    {
        Id = Guid.NewGuid(),
        QuizId = quizId,
        Type = type,
        FieldKey = fieldKey,
        Title = "Step",
        Payload = payload,
    };

    private static AdminQuizSnapshot NewSnapshot(Guid quizId, int version, string content) => new()
    {
        Id = Guid.NewGuid(),
        QuizId = quizId,
        Version = version,
        Content = content,
        PublishedAt = DateTimeOffset.UtcNow,
        PublishedBy = Actor,
    };

    private static AdminQuizSession NewSession(Guid quizId, Guid snapshotId, Guid clientId, string answers) => new()
    {
        Id = Guid.NewGuid(),
        QuizId = quizId,
        SnapshotId = snapshotId,
        ClientId = clientId,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
        Answers = answers,
    };

    private static Task<int> SaveAsync(DatabaseHost host, Action<AdminKitDbContext> change) =>
        host.InUnitAsync((c, ct) =>
        {
            change(c);
            return c.SaveChangesAsync(ct);
        });

    private Task<DatabaseHost> QuizHostAsync() =>
        DatabaseHost.CreateAsync(database, extend: (_, adminKit) => adminKit.AddQuiz());
}
