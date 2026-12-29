using AdminKit.Data;

namespace AdminKit.Challenges.Tests;

public sealed class ChallengeServiceTests
{
    private readonly MemoryChallengeStore _store = new();
    private readonly FakeAuditLog _audit = new();

    private ChallengeService Service(params string[] permissions) =>
        new(new FakeAuthorization(permissions), new FakeAdminContext(), _audit, _store);

    [Fact]
    public async Task Reading_needs_the_view_permission()
    {
        _store.Seed("one", "One");

        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service().ListAsync(CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(ChallengePermissions.Manage).GetDraftAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Single(await Service(ChallengePermissions.View).ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Every_change_needs_the_manage_permission_and_writes_no_audit_entry_when_refused()
    {
        var program = _store.Seed("one", "One", ChallengeFixtures.Day());
        var viewer = Service(ChallengePermissions.View);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.CreateAsync("two", "Two", "en", CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.SaveDraftAsync(program, "One", [], CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.PublishAsync(program, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.UnpublishAsync(program, CancellationToken.None));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => viewer.DeleteAsync(program, CancellationToken.None));

        Assert.Empty(_audit.Entries);
        Assert.False(await viewer.CanManageAsync(CancellationToken.None));
        Assert.True(await Service(ChallengePermissions.Manage).CanManageAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_lifecycle_is_audited_and_runs_as_the_admin_actor()
    {
        var service = Service(ChallengePermissions.View, ChallengePermissions.Manage);

        var created = await service.CreateAsync("morning", "Morning", "en", CancellationToken.None);
        var saved = await service.SaveDraftAsync(created, "Morning 2", [ChallengeFixtures.Day()], CancellationToken.None);
        var published = await service.PublishAsync(saved, CancellationToken.None);
        var unpublished = await service.UnpublishAsync(published, CancellationToken.None);
        await service.DeleteAsync(await service.CreateAsync("other", "Other", "uk", CancellationToken.None), CancellationToken.None);

        Assert.Equal(AdminChallengeProgram.DraftState, unpublished.State);
        Assert.Equal(["create", "save", "publish", "unpublish", "create", "delete"], _audit.Entries.Where(e => e.Outcome == AdminAuditOutcome.Attempted).Select(e => e.Entry.Action.Split('.')[1]));
        Assert.All(_audit.Entries.Where(e => e.Outcome == AdminAuditOutcome.Attempted), e => Assert.StartsWith("adminkit_challenges.", e.Entry.Action, StringComparison.Ordinal));
        Assert.Contains("create:admin-1", _store.Actors);
        Assert.Contains("publish:admin-1", _store.Actors);
    }

    [Fact]
    public async Task The_fake_store_collapses_locale_tags_that_differ_in_case_like_the_real_store()
    {
        var service = Service(ChallengePermissions.View, ChallengePermissions.Manage);
        var created = await service.CreateAsync("case", "Case", "PT-br", CancellationToken.None);
        var day = new ChallengeDay(
            new Dictionary<string, string> { ["pt-BR"] = "Primeiro", ["PT-br"] = "Segundo" },
            new Dictionary<string, string> { ["pt-br"] = "Faça" },
            new Dictionary<string, string> { ["pt-BR"] = "Bom" });

        await service.SaveDraftAsync(created, "Case", [day], CancellationToken.None);
        var draft = await _store.GetDraftAsync(created.Id, CancellationToken.None);

        Assert.Equal("pt-BR", created.DefaultLocale);
        Assert.Equal(["pt-BR"], draft!.Days[0].Lesson.Keys);
        Assert.Equal(["pt-BR"], draft.Days[0].MicroAction.Keys);
    }

    [Fact]
    public async Task A_refused_change_is_audited_as_failed_and_reaches_the_caller()
    {
        var service = Service(ChallengePermissions.Manage);

        var error = await Assert.ThrowsAsync<ChallengeException>(() => service.CreateAsync("Bad Key", "Title", "en", CancellationToken.None));

        Assert.Equal(ChallengeError.Invalid, error.Kind);
        Assert.Equal([AdminAuditOutcome.Attempted, AdminAuditOutcome.Failed], _audit.Entries.Select(e => e.Outcome));
    }

    [Fact]
    public async Task Null_arguments_are_refused()
    {
        var service = Service(ChallengePermissions.Manage);
        var program = _store.Seed("one", "One");

        await Assert.ThrowsAsync<ArgumentNullException>(() => service.SaveDraftAsync(null!, "t", [], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.SaveDraftAsync(program, "t", null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.PublishAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.UnpublishAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.DeleteAsync(null!, CancellationToken.None));
    }
}
