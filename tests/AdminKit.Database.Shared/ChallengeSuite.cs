using AdminKit.Challenges;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>The challenge tables and the store on one provider (ADR-0023): checks, the lifecycle, versions, texts per locale and the cascade.</summary>
public abstract class ChallengeSuite(IAdminDatabase database)
{
    private const string Actor = "system:test";

    private static readonly ChallengeDay[] Days =
    [
        new(Text("Lesson one ☕ Ж", "Урок один"), Text("Walk", "Прогулянка"), Text("Well done", "Молодець"), "sunrise"),
        new(Text("Lesson two"), Text("Drink water"), Text("Great")),
        new(new Dictionary<string, string> { ["en"] = "Lesson three", ["pt-BR"] = "Lição três" }, Text("Stretch"), Text("Nice"), "evening-1"),
    ];

    [Fact]
    public async Task Table_checks_refuse_a_wrong_state_or_JSON_and_a_day_position_is_unique()
    {
        using var host = await ChallengeHostAsync();
        var program = await host.Get<ChallengeStore>().CreateAsync("checks", "Checks", "en", Actor, CancellationToken.None);

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.ChallengePrograms.Add(NewProgram("bad-state", state: "other"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.ChallengePrograms.Add(NewProgram("draft-version", publishedVersion: 1))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.ChallengePrograms.Add(NewProgram("published-none", state: AdminChallengeProgram.PublishedState))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.ChallengeDays.Add(NewDay(program.Id, 0, "not json"))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.ChallengeDays.Add(NewDay(Guid.NewGuid(), 0))));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.ChallengeSnapshots.Add(NewSnapshot(program.Id, 1, "not json"))));
        await SaveAsync(host, c => c.ChallengeDays.Add(NewDay(program.Id, 0)));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(host, c => c.ChallengeDays.Add(NewDay(program.Id, 0))));
    }

    [Fact]
    public async Task Create_and_list_keep_the_key_and_refuse_a_second_program_with_the_same_key()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();

        var created = await store.CreateAsync("morning", "  Morning  ", "uk", Actor, CancellationToken.None);
        await store.CreateAsync("a-first", "A first", "en", Actor, CancellationToken.None);
        var duplicate = await Assert.ThrowsAsync<ChallengeException>(() => store.CreateAsync("morning", "Again", "en", Actor, CancellationToken.None));
        var invalid = await Assert.ThrowsAsync<ChallengeException>(() => store.CreateAsync("Bad Key", "Title", "en", Actor, CancellationToken.None));
        var badLocale = await Assert.ThrowsAsync<ChallengeException>(() => store.CreateAsync("other", "Title", "en_US", Actor, CancellationToken.None));

        Assert.Equal(("morning", "Morning", "uk", "draft", null, 1), (created.Key, created.Title, created.DefaultLocale, created.State, created.PublishedVersion, created.Version));
        Assert.Equal((ChallengeError.Conflict, ChallengeError.Invalid, ChallengeError.Invalid), (duplicate.Kind, invalid.Kind, badLocale.Kind));
        Assert.Equal(["A first", "Morning"], (await store.ListAsync(CancellationToken.None)).Select(p => p.Title));
    }

    [Fact]
    public async Task Locale_tags_are_stored_in_the_canonical_case_so_that_pt_br_and_pt_BR_are_one_key()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("case", "Case", "PT-br", Actor, CancellationToken.None);
        var day = new ChallengeDay(
            new Dictionary<string, string> { ["pt-BR"] = "Primeiro", ["PT-br"] = "Segundo" },
            new Dictionary<string, string> { ["pt-br"] = "Faça" },
            new Dictionary<string, string> { ["pt-BR"] = "Bom" });

        Assert.Equal("pt-BR", program.DefaultLocale);
        await store.SaveDraftAsync(program.Id, program.Version, "Case", [day], Actor, CancellationToken.None);
        var draft = await store.GetDraftAsync(program.Id, CancellationToken.None);

        Assert.Equal(["pt-BR"], draft!.Days[0].Lesson.Keys);
        Assert.Equal(["pt-BR"], draft.Days[0].MicroAction.Keys);
    }

    [Fact]
    public async Task A_saved_draft_keeps_the_order_every_locale_the_art_key_and_the_unicode_text()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("round-trip", "Round trip", "en", Actor, CancellationToken.None);

        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Round trip 2", Days, Actor, CancellationToken.None);
        var draft = await store.GetDraftAsync(program.Id, CancellationToken.None);

        Assert.Equal(2, saved.Version);
        Assert.Equal("Round trip 2", draft!.Program.Title);
        Assert.Equal(Days.Select(Describe), draft.Days.Select(Describe));
        Assert.Equal("Прогулянка", draft.Days[0].MicroAction["uk"]);
        Assert.Equal("Lição três", draft.Days[2].Lesson["pt-BR"]);
        Assert.Null(draft.Days[1].ArtKey);
        Assert.Null(await store.GetDraftAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task A_second_save_replaces_the_days()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("replace", "Replace", "en", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Replace", Days, Actor, CancellationToken.None);

        await store.SaveDraftAsync(program.Id, saved.Version, "Replace", [Days[2], Days[0]], Actor, CancellationToken.None);

        var draft = await store.GetDraftAsync(program.Id, CancellationToken.None);
        Assert.Equal(["evening-1", "sunrise"], draft!.Days.Select(d => d.ArtKey));
    }

    [Fact]
    public async Task A_save_with_an_old_version_a_missing_program_or_invalid_days_changes_nothing()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("refuse", "Refuse", "en", Actor, CancellationToken.None);
        await store.SaveDraftAsync(program.Id, program.Version, "Refuse", [Days[0]], Actor, CancellationToken.None);

        var stale = await Assert.ThrowsAsync<ChallengeException>(() => store.SaveDraftAsync(program.Id, program.Version, "Refuse", Days, Actor, CancellationToken.None));
        var missing = await Assert.ThrowsAsync<ChallengeException>(() => store.SaveDraftAsync(Guid.NewGuid(), 1, "Refuse", Days, Actor, CancellationToken.None));
        var noDefault = new ChallengeDay(Text("L"), new Dictionary<string, string> { ["uk"] = "Дія" }, Text("C"));
        var invalid = await Assert.ThrowsAsync<ChallengeException>(() => store.SaveDraftAsync(program.Id, 2, "Refuse", [noDefault], Actor, CancellationToken.None));

        Assert.Equal((ChallengeError.Conflict, ChallengeError.NotFound, ChallengeError.Invalid), (stale.Kind, missing.Kind, invalid.Kind));
        Assert.Single((await store.GetDraftAsync(program.Id, CancellationToken.None))!.Days);
    }

    [Fact]
    public async Task Publish_makes_a_snapshot_that_later_edits_do_not_change_and_a_republish_makes_the_next_version()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("lifecycle", "Lifecycle", "en", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Lifecycle", Days, Actor, CancellationToken.None);
        Assert.Null(await store.GetPublishedAsync("lifecycle", CancellationToken.None));
        Assert.Empty(await store.ListPublishedAsync(CancellationToken.None));

        var published = await store.PublishAsync(program.Id, saved.Version, Actor, CancellationToken.None);
        var live1 = (await store.GetPublishedAsync("lifecycle", CancellationToken.None))!;
        var edited = await store.SaveDraftAsync(program.Id, published.Version, "Lifecycle v2", [Days[0]], Actor, CancellationToken.None);
        var stillLive = (await store.GetPublishedAsync("lifecycle", CancellationToken.None))!;
        var republished = await store.PublishAsync(program.Id, edited.Version, Actor, CancellationToken.None);
        var live2 = (await store.GetPublishedAsync("lifecycle", CancellationToken.None))!;

        Assert.Equal(("published", 1), (published.State, published.PublishedVersion));
        Assert.Equal(("Lifecycle", 1, 1, "en"), (live1.Title, live1.Version, live1.SchemaVersion, live1.DefaultLocale));
        Assert.Equal(Days.Select(Describe), live1.Days.Select(Describe));
        Assert.Equal(3, stillLive.Days.Count);
        Assert.Equal(("published", 2), (republished.State, republished.PublishedVersion));
        Assert.Equal(("Lifecycle v2", 2, 1), (live2.Title, live2.Version, live2.Days.Count));
        var list = await store.ListPublishedAsync(CancellationToken.None);
        Assert.Equal(new ChallengePublishedInfo("lifecycle", "Lifecycle v2", 2, "en", 1), Assert.Single(list));
        await using var context = await host.ContextAsync();
        Assert.Equal([1, 2], await context.ChallengeSnapshots.OrderBy(s => s.Version).Select(s => s.Version).ToListAsync());
    }

    [Fact]
    public async Task The_delivery_service_serves_the_live_snapshot_with_all_locales()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("served", "Served", "en", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Served", Days, Actor, CancellationToken.None);
        await store.PublishAsync(program.Id, saved.Version, Actor, CancellationToken.None);

        var document = await host.Get<ChallengeDelivery>().GetPublishedAsync("served");

        Assert.Equal(("served", 1), (document!.ProgramKey, document.Version));
        var days = System.Text.Json.JsonDocument.Parse(document.Json).RootElement.GetProperty("days");
        Assert.Equal("Урок один", days[0].GetProperty("lesson").GetProperty("uk").GetString());
        Assert.Equal("Lição três", days[2].GetProperty("lesson").GetProperty("pt-BR").GetString());
        Assert.Null(await host.Get<ChallengeDelivery>().GetPublishedAsync("nope"));
    }

    [Fact]
    public async Task Publish_with_configured_locales_stores_the_default_text_in_each_empty_locale()
    {
        using var host = await ChallengeHostAsync(o =>
        {
            o.Locales.Add("uk");
            o.Locales.Add("pt-BR");
        });
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("fallback", "Fallback", "en", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Fallback", Days, Actor, CancellationToken.None);

        await store.PublishAsync(program.Id, saved.Version, Actor, CancellationToken.None);

        var document = await host.Get<ChallengeDelivery>().GetPublishedAsync("fallback");
        var days = System.Text.Json.JsonDocument.Parse(document!.Json).RootElement.GetProperty("days");
        Assert.Equal(["en", "pt-BR", "uk"], Locales(days[0].GetProperty("lesson")));
        Assert.Equal("Урок один", days[0].GetProperty("lesson").GetProperty("uk").GetString());
        Assert.Equal("Lesson one ☕ Ж", days[0].GetProperty("lesson").GetProperty("pt-BR").GetString());
        Assert.Equal(["en", "pt-BR", "uk"], Locales(days[1].GetProperty("microAction")));
        Assert.Equal("Drink water", days[1].GetProperty("microAction").GetProperty("pt-BR").GetString());
        Assert.Equal(["en", "pt-BR", "uk"], Locales(days[2].GetProperty("lesson")));
        Assert.Equal("Lição três", days[2].GetProperty("lesson").GetProperty("pt-BR").GetString());
        Assert.Equal("Lesson three", days[2].GetProperty("lesson").GetProperty("uk").GetString());
    }

    private static string[] Locales(System.Text.Json.JsonElement text) =>
        [.. text.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal)];

    [Fact]
    public async Task Unpublish_stops_serving_but_keeps_the_snapshots_and_the_next_publish_continues_the_numbers()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("unpublish", "Unpublish", "en", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Unpublish", Days, Actor, CancellationToken.None);
        var published = await store.PublishAsync(program.Id, saved.Version, Actor, CancellationToken.None);

        var unpublished = await store.UnpublishAsync(program.Id, published.Version, Actor, CancellationToken.None);
        Assert.Null(await store.GetPublishedAsync("unpublish", CancellationToken.None));
        var again = await store.PublishAsync(program.Id, unpublished.Version, Actor, CancellationToken.None);

        Assert.Equal(("draft", null), (unpublished.State, unpublished.PublishedVersion));
        Assert.Equal(2, again.PublishedVersion);
        await using var context = await host.ContextAsync();
        Assert.Equal(2, await context.ChallengeSnapshots.CountAsync(s => s.ProgramId == program.Id));
    }

    [Fact]
    public async Task Publish_refuses_an_empty_draft_a_missing_program_and_an_old_version()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("empty", "Empty", "en", Actor, CancellationToken.None);

        var empty = await Assert.ThrowsAsync<ChallengeException>(() => store.PublishAsync(program.Id, program.Version, Actor, CancellationToken.None));
        var missing = await Assert.ThrowsAsync<ChallengeException>(() => store.PublishAsync(Guid.NewGuid(), 1, Actor, CancellationToken.None));
        var stale = await Assert.ThrowsAsync<ChallengeException>(() => store.UnpublishAsync(program.Id, 99, Actor, CancellationToken.None));

        Assert.Equal((ChallengeError.Invalid, ChallengeError.NotFound, ChallengeError.Conflict), (empty.Kind, missing.Kind, stale.Kind));
        await using var context = await host.ContextAsync();
        Assert.False(await context.ChallengeSnapshots.AnyAsync());
    }

    [Fact]
    public async Task Two_publishes_that_read_the_same_version_cannot_both_win()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("race", "Race", "en", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Race", Days, Actor, CancellationToken.None);

        var results = await Task.WhenAll(Run(), Run());

        Assert.Equal(1, results.Count(r => r is null));
        Assert.Equal(ChallengeError.Conflict, results.Single(r => r is not null)!.Kind);
        await using var context = await host.ContextAsync();
        Assert.Equal([1], await context.ChallengeSnapshots.Select(s => s.Version).ToListAsync());

        async Task<ChallengeException?> Run()
        {
            try
            {
                await store.PublishAsync(program.Id, saved.Version, Actor, CancellationToken.None);
                return null;
            }
            catch (ChallengeException ex)
            {
                return ex;
            }
        }
    }

    [Fact]
    public async Task Delete_removes_a_draft_with_its_days_but_refuses_a_program_that_was_published()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var draft = await store.CreateAsync("gone", "Gone", "en", Actor, CancellationToken.None);
        var savedDraft = await store.SaveDraftAsync(draft.Id, draft.Version, "Gone", Days, Actor, CancellationToken.None);
        var kept = await store.CreateAsync("kept", "Kept", "en", Actor, CancellationToken.None);
        var savedKept = await store.SaveDraftAsync(kept.Id, kept.Version, "Kept", Days, Actor, CancellationToken.None);
        var publishedKept = await store.PublishAsync(kept.Id, savedKept.Version, Actor, CancellationToken.None);
        var unpublished = await store.UnpublishAsync(kept.Id, publishedKept.Version, Actor, CancellationToken.None);

        var stale = await Assert.ThrowsAsync<ChallengeException>(() => store.DeleteAsync(draft.Id, 99, CancellationToken.None));
        await store.DeleteAsync(draft.Id, savedDraft.Version, CancellationToken.None);
        var published = await Assert.ThrowsAsync<ChallengeException>(() => store.DeleteAsync(kept.Id, unpublished.Version, CancellationToken.None));
        var missing = await Assert.ThrowsAsync<ChallengeException>(() => store.DeleteAsync(draft.Id, 1, CancellationToken.None));

        Assert.Equal((ChallengeError.Conflict, ChallengeError.Conflict, ChallengeError.NotFound), (stale.Kind, published.Kind, missing.Kind));
        await using var context = await host.ContextAsync();
        Assert.Equal(["kept"], await context.ChallengePrograms.Select(p => p.Key).ToListAsync());
        Assert.Equal(3, await context.ChallengeDays.CountAsync());
        Assert.Equal(1, await context.ChallengeSnapshots.CountAsync());
    }

    [Fact]
    public async Task Deleting_a_program_row_removes_its_days_and_snapshots_together()
    {
        using var host = await ChallengeHostAsync();
        var store = host.Get<ChallengeStore>();
        var program = await store.CreateAsync("cascade", "Cascade", "en", Actor, CancellationToken.None);
        var saved = await store.SaveDraftAsync(program.Id, program.Version, "Cascade", Days, Actor, CancellationToken.None);
        await store.PublishAsync(program.Id, saved.Version, Actor, CancellationToken.None);

        await host.InUnitAsync((c, ct) => c.ChallengePrograms.Where(p => p.Id == program.Id).ExecuteDeleteAsync(ct));

        await using var context = await host.ContextAsync();
        Assert.False(await context.ChallengeDays.AnyAsync());
        Assert.False(await context.ChallengeSnapshots.AnyAsync());
    }

    private static Dictionary<string, string> Text(string en, string? uk = null)
    {
        var map = new Dictionary<string, string> { ["en"] = en };
        if (uk is not null)
        {
            map["uk"] = uk;
        }

        return map;
    }

    private static string Describe(ChallengeDay day) =>
        string.Join('|', Flat(day.Lesson), Flat(day.MicroAction), Flat(day.Cheer), day.ArtKey ?? "-");

    private static string Flat(IReadOnlyDictionary<string, string> text) =>
        string.Join(',', text.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"));

    private static AdminChallengeProgram NewProgram(string key, string state = AdminChallengeProgram.DraftState, int? publishedVersion = null) => new()
    {
        Id = Guid.NewGuid(),
        Key = key,
        Title = key,
        DefaultLocale = "en",
        State = state,
        PublishedVersion = publishedVersion,
        UpdatedBy = Actor,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
        Version = 1,
    };

    private static AdminChallengeDay NewDay(Guid programId, int position, string payload = """{"lesson":{"en":"l"},"microAction":{"en":"a"},"cheer":{"en":"c"}}""") => new()
    {
        Id = Guid.NewGuid(),
        ProgramId = programId,
        Position = position,
        Payload = payload,
    };

    private static AdminChallengeSnapshot NewSnapshot(Guid programId, int version, string content) => new()
    {
        Id = Guid.NewGuid(),
        ProgramId = programId,
        Version = version,
        Content = content,
        PublishedAt = DateTimeOffset.UtcNow,
        PublishedBy = Actor,
    };

    private static Task<int> SaveAsync(DatabaseHost host, Action<AdminKitDbContext> change) =>
        host.InUnitAsync((c, ct) =>
        {
            change(c);
            return c.SaveChangesAsync(ct);
        });

    private Task<DatabaseHost> ChallengeHostAsync(Action<ChallengeOptions>? configure = null) =>
        DatabaseHost.CreateAsync(database, extend: (_, adminKit) => adminKit.AddChallenges(configure));
}
