using AdminKit.Data;

namespace AdminKit.Quiz.Tests;

public sealed class QuizServiceTests
{
    private readonly MemoryQuizStore _store = new();
    private readonly FakeAuditLog _audit = new();

    private QuizService Service(params string[] permissions) =>
        new(new FakeAuthorization(permissions), new FakeAdminContext(), _audit, _store);

    [Fact]
    public async Task Reading_needs_the_view_permission()
    {
        _store.Seed("one", "One");

        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service().ListAsync(CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(QuizPermissions.Manage).GetDraftAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Single(await Service(QuizPermissions.View).ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Every_change_needs_the_manage_permission_and_writes_no_audit_entry_when_refused()
    {
        var quiz = _store.Seed("one", "One", QuizFixtures.Info());
        var viewer = Service(QuizPermissions.View);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.CreateAsync("two", "Two", CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.SaveDraftAsync(quiz, "One", [], CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.PublishAsync(quiz, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.UnpublishAsync(quiz, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.DeleteAsync(quiz, CancellationToken.None));

        Assert.Empty(_audit.Entries);
        Assert.False(await viewer.CanManageAsync(CancellationToken.None));
        Assert.True(await Service(QuizPermissions.Manage).CanManageAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_lifecycle_is_audited_with_the_quiz_ID()
    {
        var service = Service(QuizPermissions.View, QuizPermissions.Manage);

        var created = await service.CreateAsync("onboarding", "Onboarding", CancellationToken.None);
        var saved = await service.SaveDraftAsync(created, "Onboarding 2", [QuizFixtures.Info()], CancellationToken.None);
        var published = await service.PublishAsync(saved, CancellationToken.None);
        var unpublished = await service.UnpublishAsync(published, CancellationToken.None);

        Assert.Equal(AdminQuiz.DraftState, unpublished.State);
        Assert.Equal(
            ["adminkit_quiz.create", "adminkit_quiz.save", "adminkit_quiz.publish", "adminkit_quiz.unpublish"],
            _audit.Entries.Where(e => e.Outcome == AdminAuditOutcome.Attempted).Select(e => e.Entry.Action));
        Assert.All(_audit.Entries.Where(e => e.Entry.Action != "adminkit_quiz.create"), e => Assert.Equal(created.Id.ToString("D"), e.Entry.TargetId));
        Assert.Equal(4, _audit.Entries.Count(e => e.Outcome == AdminAuditOutcome.Succeeded));
        // The audit entry has no actor field: the real audit log takes it from the admin context. The store gets it from the service.
        Assert.Equal(["create:admin-1", "save:admin-1", "publish:admin-1", "unpublish:admin-1"], _store.Actors);
    }

    [Fact]
    public async Task A_refused_change_is_a_failed_audit_entry_and_a_quiz_exception()
    {
        var service = Service(QuizPermissions.Manage);
        var empty = _store.Seed("empty", "Empty");

        var error = await Assert.ThrowsAsync<QuizException>(() => service.PublishAsync(empty, CancellationToken.None));

        Assert.Equal(QuizError.Invalid, error.Kind);
        Assert.Contains(_audit.Entries, e => e.Outcome == AdminAuditOutcome.Failed && e.Entry.Action == "adminkit_quiz.publish");
    }

    [Fact]
    public async Task A_delete_of_a_published_quiz_is_refused_and_a_never_published_one_is_removed()
    {
        var service = Service(QuizPermissions.View, QuizPermissions.Manage);
        var draft = _store.Seed("draft", "Draft");
        var live = await service.PublishAsync(_store.Seed("live", "Live", QuizFixtures.Info()), CancellationToken.None);

        await service.DeleteAsync(draft, CancellationToken.None);
        var refused = await Assert.ThrowsAsync<QuizException>(() => service.DeleteAsync(live, CancellationToken.None));

        Assert.Equal(QuizError.Conflict, refused.Kind);
        Assert.Equal(["live"], (await service.ListAsync(CancellationToken.None)).Select(q => q.Key));
    }

    [Fact]
    public async Task Null_arguments_are_refused()
    {
        var service = Service(QuizPermissions.Manage);

        await Assert.ThrowsAsync<ArgumentNullException>(() => service.SaveDraftAsync(null!, "t", [], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.SaveDraftAsync(_store.Seed("a", "A"), "t", null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.PublishAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.UnpublishAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.DeleteAsync(null!, CancellationToken.None));
    }
}
