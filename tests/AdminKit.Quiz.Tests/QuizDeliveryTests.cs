using System.Text.Json;
using AdminKit.Data;
using AdminKit.Quiz;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Quiz.Tests;

public sealed class QuizDeliveryTests
{
    private static readonly Guid Client = Guid.NewGuid();

    private static QuizSnapshot Published(int version = 2) =>
        new(QuizSnapshot.CurrentSchemaVersion, "onboarding", "Onboarding", version,
            [QuizFixtures.Info(), QuizFixtures.Single(), QuizFixtures.Multi(), QuizFixtures.Slider()]);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static (QuizDelivery Delivery, FakeStore Store, RecordingHandler Handler) Create(QuizSnapshot? snapshot)
    {
        var store = new FakeStore(snapshot);
        var handler = new RecordingHandler();
        return (new QuizDelivery(store, [handler]), store, handler);
    }

    [Fact]
    public async Task The_read_model_is_the_snapshot_document_with_ordered_steps()
    {
        var (delivery, _, _) = Create(Published(3));

        var document = await delivery.GetPublishedAsync("onboarding");

        Assert.NotNull(document);
        Assert.Equal(("onboarding", 3), (document.QuizKey, document.Version));
        using var parsed = JsonDocument.Parse(document.Json);
        var root = parsed.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Onboarding", root.GetProperty("title").GetString());
        Assert.Equal(["info", "single", "multi", "slider"], root.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("type").GetString()));
        var single = root.GetProperty("steps")[1];
        Assert.Equal("plan", single.GetProperty("fieldKey").GetString());
        Assert.Equal("a", single.GetProperty("options")[0].GetProperty("key").GetString());
        Assert.False(root.GetProperty("steps")[0].TryGetProperty("fieldKey", out _));
    }

    [Fact]
    public async Task A_republish_between_the_read_and_the_save_stores_nothing_and_asks_for_the_new_version()
    {
        var (delivery, store, handler) = Create(Published());
        store.Outcome = QuizSaveOutcome.VersionMismatch;
        store.Republished = Published() with { Version = 3 };

        var result = await delivery.SubmitAsync("onboarding", Client, 2, Json("""{"plan":"b","topics":["x"],"level":4}"""));

        Assert.Equal((QuizSubmitStatus.VersionMismatch, 3), (result.Status, result.PublishedVersion));
        Assert.Empty(store.Saved);
        Assert.Empty(handler.Received);
    }

    [Fact]
    public async Task An_unpublish_between_the_read_and_the_save_is_not_published()
    {
        var (delivery, store, handler) = Create(Published());
        store.Outcome = QuizSaveOutcome.NotPublished;

        var result = await delivery.SubmitAsync("onboarding", Client, 2, Json("""{"plan":"b","topics":["x"],"level":4}"""));

        Assert.Equal((QuizSubmitStatus.NotPublished, (int?)null), (result.Status, result.PublishedVersion));
        Assert.Empty(store.Saved);
        Assert.Empty(handler.Received);
    }

    [Fact]
    public async Task The_read_model_is_null_when_nothing_is_published()
    {
        var (delivery, _, _) = Create(null);

        Assert.Null(await delivery.GetPublishedAsync("onboarding"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => delivery.GetPublishedAsync(null!));
    }

    [Fact]
    public async Task Valid_answers_are_stored_and_handed_to_the_host_with_typed_values()
    {
        var (delivery, store, handler) = Create(Published());

        var result = await delivery.SubmitAsync("onboarding", Client, 2, Json("""{"plan":"b","topics":["x","z"],"level":4}"""));

        Assert.Equal((QuizSubmitStatus.Accepted, 2), (result.Status, result.PublishedVersion));
        var saved = Assert.Single(store.Saved);
        Assert.Equal((Client, true), (saved.ClientId, saved.Complete));
        var set = Assert.Single(handler.Received);
        Assert.Equal(("onboarding", Client, 2, true), (set.QuizKey, set.ClientId, set.Version, set.Complete));
        Assert.Equal(["plan", "topics", "level"], set.Answers.Select(a => a.FieldKey));
        Assert.Equal((QuizAnswerKind.SingleChoice, (int?)null), (set.Answers[0].Kind, set.Answers[0].Number));
        Assert.Equal(["b"], set.Answers[0].Choices);
        Assert.Equal(["x", "z"], set.Answers[1].Choices);
        Assert.Equal((QuizAnswerKind.Slider, 4), (set.Answers[2].Kind, set.Answers[2].Number));
        Assert.True(store.HandlersSawStoredAnswers);
    }

    [Fact]
    public async Task A_partial_send_is_allowed_when_not_complete_and_refused_when_complete()
    {
        var (delivery, store, handler) = Create(Published());

        var complete = await delivery.SubmitAsync("onboarding", Client, 2, Json("""{"plan":"a"}"""));
        var partial = await delivery.SubmitAsync("onboarding", Client, 2, Json("""{"plan":"a"}"""), complete: false);

        Assert.Equal(QuizSubmitStatus.Invalid, complete.Status);
        Assert.Contains("'topics' has no answer.", complete.Problems);
        Assert.Equal(QuizSubmitStatus.Accepted, partial.Status);
        Assert.False(Assert.Single(store.Saved).Complete);
        Assert.False(Assert.Single(handler.Received).Complete);
    }

    [Theory]
    [InlineData("""{"plan":"nope","topics":["x"],"level":4}""")]
    [InlineData("""{"plan":"a","topics":["x"],"level":4,"extra":1}""")]
    [InlineData("""{"plan":"a","topics":["x"],"level":3}""")]
    [InlineData("""[1]""")]
    public async Task Invalid_answers_store_nothing_and_do_not_reach_the_host(string answers)
    {
        var (delivery, store, handler) = Create(Published());

        var result = await delivery.SubmitAsync("onboarding", Client, 2, Json(answers));

        Assert.Equal((QuizSubmitStatus.Invalid, 2), (result.Status, result.PublishedVersion));
        Assert.NotEmpty(result.Problems);
        Assert.Empty(store.Saved);
        Assert.Empty(handler.Received);
    }

    [Fact]
    public async Task A_missing_answers_document_or_an_empty_client_id_is_invalid()
    {
        var (delivery, store, _) = Create(Published());

        var none = await delivery.SubmitAsync("onboarding", Client, 2, default);
        var empty = await delivery.SubmitAsync("onboarding", Guid.Empty, 2, Json("""{"plan":"a","topics":["x"],"level":4}"""));

        Assert.Equal(["The answers are required."], none.Problems);
        Assert.Equal(["The client id is required."], empty.Problems);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task A_version_that_is_not_the_published_one_is_a_conflict_with_the_published_version()
    {
        var (delivery, store, handler) = Create(Published(5));

        var result = await delivery.SubmitAsync("onboarding", Client, 4, Json("""{"plan":"a","topics":["x"],"level":4}"""));

        Assert.Equal((QuizSubmitStatus.VersionMismatch, 5), (result.Status, result.PublishedVersion));
        Assert.Empty(store.Saved);
        Assert.Empty(handler.Received);
    }

    [Fact]
    public async Task Nothing_published_is_reported_also_when_the_quiz_vanishes_during_the_send()
    {
        var (delivery, store, _) = Create(null);
        var none = await delivery.SubmitAsync("onboarding", Client, 1, Json("{}"));

        var (racing, racingStore, _) = Create(Published());
        racingStore.Outcome = QuizSaveOutcome.NotPublished;
        var gone = await racing.SubmitAsync("onboarding", Client, 2, Json("""{"plan":"a","topics":["x"],"level":4}"""));

        Assert.Equal(QuizSubmitStatus.NotPublished, none.Status);
        Assert.Null(none.PublishedVersion);
        Assert.Equal(QuizSubmitStatus.NotPublished, gone.Status);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task Retention_calls_pass_through_to_the_store()
    {
        var (delivery, store, _) = Create(Published());
        var cutoff = DateTimeOffset.UtcNow;

        var deleted = await delivery.DeleteSessionsOlderThanAsync(cutoff, "onboarding");
        var one = await delivery.DeleteSessionAsync("onboarding", Client);

        Assert.Equal(7, deleted);
        Assert.True(one);
        Assert.Equal((cutoff, "onboarding"), store.RetentionCall);
        await Assert.ThrowsAsync<ArgumentNullException>(() => delivery.DeleteSessionAsync(null!, Client));
    }

    [Fact]
    public async Task The_get_endpoint_serves_the_document_or_404()
    {
        var (delivery, _, _) = Create(Published());
        var (none, _, _) = Create(null);

        var ok = await QuizEndpointHandlers.GetAsync("onboarding", delivery, CancellationToken.None);
        var missing = await QuizEndpointHandlers.GetAsync("onboarding", none, CancellationToken.None);

        var content = Assert.IsType<ContentHttpResult>(ok);
        Assert.Equal("application/json", content.ContentType);
        Assert.Contains("\"version\":2", content.ResponseContent, StringComparison.Ordinal);
        Assert.IsType<NotFound>(missing);
    }

    [Fact]
    public async Task The_answers_endpoint_maps_each_result_to_a_status()
    {
        var good = new QuizAnswersRequest(Client, 2, Json("""{"plan":"a","topics":["x"],"level":4}"""));
        var (delivery, _, _) = Create(Published());
        var (none, _, _) = Create(null);

        Assert.Equal(200, await StatusAsync(good, delivery));
        Assert.Equal(404, await StatusAsync(good, none));
        Assert.Equal(409, await StatusAsync(good with { Version = 1 }, delivery));
        Assert.Equal(400, await StatusAsync(good with { Answers = Json("""{"plan":"zzz"}""") }, delivery));
        Assert.Equal(400, await StatusAsync(good with { Answers = null }, delivery));
        Assert.Equal(400, await StatusAsync(null, delivery));
        Assert.Equal("{\"publishedVersion\":2}", await BodyAsync(good with { Version = 1 }, delivery));
        Assert.Equal("{\"version\":2,\"complete\":true}", await BodyAsync(good, delivery));
    }

    [Fact]
    public void MapQuizEndpoints_refuses_bad_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => Microsoft.AspNetCore.Builder.QuizEndpointRouteBuilderExtensions.MapQuizEndpoints(null!));
    }

    private static async Task<int> StatusAsync(QuizAnswersRequest? request, QuizDelivery delivery)
    {
        var (status, _) = await ExecuteAsync(request, delivery);
        return status;
    }

    private static async Task<string> BodyAsync(QuizAnswersRequest? request, QuizDelivery delivery) => (await ExecuteAsync(request, delivery)).Body;

    private static async Task<(int Status, string Body)> ExecuteAsync(QuizAnswersRequest? request, QuizDelivery delivery)
    {
        var result = await QuizEndpointHandlers.PostAnswersAsync("onboarding", request, delivery, CancellationToken.None);
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider() };
        context.Response.Body = new MemoryStream();
        await result.ExecuteAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    private sealed class RecordingHandler : IQuizAnswersHandler
    {
        public List<QuizAnswerSet> Received { get; } = [];

        public Task HandleAsync(QuizAnswerSet answers, CancellationToken cancellationToken)
        {
            Received.Add(answers);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore(QuizSnapshot? snapshot) : IQuizDeliveryStore
    {
        public List<(Guid ClientId, string Answers, bool Complete)> Saved { get; } = [];

        public Exception? Fail { get; set; }

        public (DateTimeOffset, string?)? RetentionCall { get; private set; }

        public bool HandlersSawStoredAnswers => Saved.Count > 0;

        public Task<(Guid SnapshotId, QuizSnapshot Snapshot)?> GetPublishedAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(snapshot is null ? null : ((Guid, QuizSnapshot)?)(Guid.NewGuid(), ++reads > 1 && Republished is not null ? Republished : snapshot));

        public QuizSaveOutcome Outcome { get; set; } = QuizSaveOutcome.Saved;

        /// <summary>The snapshot that a re-read gives after the save refused (a republish between the read and the save).</summary>
        public QuizSnapshot? Republished { get; set; }

        private int reads;

        public Task<QuizSaveOutcome> SaveSessionAsync(string quizKey, Guid snapshotId, Guid clientId, string answersJson, bool complete, CancellationToken cancellationToken)
        {
            if (Fail is not null)
            {
                throw Fail;
            }

            if (Outcome == QuizSaveOutcome.Saved)
            {
                Saved.Add((clientId, answersJson, complete));
            }

            return Task.FromResult(Outcome);
        }

        public Task<int> DeleteSessionsAsync(DateTimeOffset cutoff, string? quizKey, CancellationToken cancellationToken)
        {
            RetentionCall = (cutoff, quizKey);
            return Task.FromResult(7);
        }

        public Task<bool> DeleteSessionAsync(string quizKey, Guid clientId, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
