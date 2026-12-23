using System.Text.Json;
using AdminKit.Data;

namespace AdminKit.Quiz;

/// <summary>The storage that <see cref="QuizDelivery"/> needs (the quiz store, or a fake in tests).</summary>
internal interface IQuizDeliveryStore
{
    Task<(Guid SnapshotId, QuizSnapshot Snapshot)?> GetPublishedAsync(string key, CancellationToken cancellationToken);

    Task<QuizSaveOutcome> SaveSessionAsync(string quizKey, Guid snapshotId, Guid clientId, string answersJson, bool complete, CancellationToken cancellationToken);

    Task<int> DeleteSessionsAsync(DateTimeOffset cutoff, string? quizKey, CancellationToken cancellationToken);

    Task<bool> DeleteSessionAsync(string quizKey, Guid clientId, CancellationToken cancellationToken);
}

/// <summary>The result of storing a session.</summary>
internal enum QuizSaveOutcome
{
    /// <summary>The session is stored.</summary>
    Saved,

    /// <summary>The quiz does not exist or is not published (any more).</summary>
    NotPublished,

    /// <summary>The snapshot that was answered is not the live one (any more).</summary>
    VersionMismatch,
}

/// <summary>The published version of a quiz, ready to be served to a client.</summary>
/// <param name="QuizKey">The key of the quiz.</param>
/// <param name="Version">The published snapshot version; a client sends it back with its answers.</param>
/// <param name="Json">
/// The JSON document of the snapshot (ADR-0021), to serve as it is with the content type <c>application/json</c>:
/// <c>schemaVersion</c>, <c>quizKey</c>, <c>title</c>, <c>version</c> and <c>steps</c> in order. A step has
/// <c>type</c> (<c>info</c>, <c>single</c>, <c>multi</c> or <c>slider</c>), <c>fieldKey</c> (questions only),
/// <c>title</c>, and when set <c>text</c>, <c>backgroundImageUrl</c>, <c>options</c> (<c>key</c>, <c>label</c>)
/// and <c>slider</c> (<c>min</c>, <c>max</c>, <c>step</c>, <c>minLabel</c>, <c>maxLabel</c>). Properties without a value are left out.
/// </param>
public sealed record QuizPublishedDocument(string QuizKey, int Version, string Json);

/// <summary>The result kind of <see cref="QuizDelivery.SubmitAsync"/>.</summary>
public enum QuizSubmitStatus
{
    /// <summary>The answers are valid and stored.</summary>
    Accepted,

    /// <summary>The quiz does not exist or is not published.</summary>
    NotPublished,

    /// <summary>The client answered another version than the published one; it must fetch the quiz again.</summary>
    VersionMismatch,

    /// <summary>The client id or the answers break the rules of the snapshot; nothing is stored.</summary>
    Invalid,
}

/// <summary>The result of <see cref="QuizDelivery.SubmitAsync"/>.</summary>
/// <param name="Status">The kind of the result.</param>
/// <param name="PublishedVersion">The published version (null when the quiz is not published).</param>
/// <param name="Problems">What is wrong, for <see cref="QuizSubmitStatus.Invalid"/>; empty otherwise.</param>
public sealed record QuizSubmitResult(QuizSubmitStatus Status, int? PublishedVersion, IReadOnlyList<string> Problems);

/// <summary>The kind of an answer, from the type of its step.</summary>
public enum QuizAnswerKind
{
    /// <summary>One option of a single choice step: <see cref="QuizAnswer.Choices"/> has one key.</summary>
    SingleChoice,

    /// <summary>One or more options of a multiple choice step.</summary>
    MultiChoice,

    /// <summary>A whole number of a slider step: <see cref="QuizAnswer.Number"/>.</summary>
    Slider,
}

/// <summary>One validated answer.</summary>
/// <param name="FieldKey">The field key of the question.</param>
/// <param name="Kind">The kind of the answer.</param>
/// <param name="Choices">The option keys (never the labels); empty for a slider.</param>
/// <param name="Number">The slider value; null for a choice.</param>
public sealed record QuizAnswer(string FieldKey, QuizAnswerKind Kind, IReadOnlyList<string> Choices, int? Number);

/// <summary>The validated answers of one client, as the host receives them.</summary>
/// <param name="QuizKey">The key of the quiz.</param>
/// <param name="ClientId">The anonymous GUID of the client. It proves nothing about who the client is.</param>
/// <param name="Version">The snapshot version that the answers belong to.</param>
/// <param name="Complete">True when the client sent every question (the last send); false for a partial send.</param>
/// <param name="Answers">The answers, in the order of the steps of the quiz.</param>
public sealed record QuizAnswerSet(string QuizKey, Guid ClientId, int Version, bool Complete, IReadOnlyList<QuizAnswer> Answers);

/// <summary>
/// The host port of the quiz answers: the host implements it and registers it (<c>services.AddScoped&lt;IQuizAnswersHandler, ...&gt;()</c>)
/// to map the answers to its own domain, for example into a user profile at registration. Every registered
/// handler is called, in registration order, after the answers are stored.
/// </summary>
public interface IQuizAnswersHandler
{
    /// <summary>
    /// Receives a validated answer set. The answers are already stored, so an exception does not undo them:
    /// the intake passes it on, and the client may send the same answers again (a send replaces the earlier one), so
    /// keep the handler idempotent. It runs in the request of the client; do slow work in the background.
    /// </summary>
    /// <param name="answers">The answers.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    Task HandleAsync(QuizAnswerSet answers, CancellationToken cancellationToken);
}

/// <summary>
/// The delivery side of the quiz module: the published quiz for the clients, the answers intake and the
/// retention of the sessions. It makes no authorization decision: the host chooses who may call it (see
/// <c>MapQuizEndpoints</c>), and the client GUID proves nothing about identity.
/// </summary>
public sealed class QuizDelivery
{
    private readonly IQuizDeliveryStore store;
    private readonly IQuizAnswersHandler[] handlers;

    internal QuizDelivery(IQuizDeliveryStore store, IEnumerable<IQuizAnswersHandler> handlers)
    {
        this.store = store;
        this.handlers = [.. handlers];
    }

    /// <summary>Gets the published version of the quiz, or null when the quiz does not exist or is not published.</summary>
    /// <param name="quizKey">The key of the quiz.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <exception cref="InvalidDataException">The stored snapshot cannot be read by this version.</exception>
    public async Task<QuizPublishedDocument?> GetPublishedAsync(string quizKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quizKey);
        var published = await store.GetPublishedAsync(quizKey, cancellationToken).ConfigureAwait(false);
        return published is { } p ? new QuizPublishedDocument(p.Snapshot.QuizKey, p.Snapshot.Version, QuizJson.Write(p.Snapshot)) : null;
    }

    /// <summary>
    /// Stores the answers of a client. The answers are checked against the published snapshot: an unknown field,
    /// an unknown option, a wrong value or (when <paramref name="complete"/>) a missing question is refused, and
    /// nothing is stored. A client that sends again (same quiz and client id) replaces its answers and is set to
    /// the version that it sent (ADR-0021). A partial send after a complete one replaces the answers and clears the completion time (the session is no longer complete). After the storage, every <see cref="IQuizAnswersHandler"/> gets the typed answers.
    /// </summary>
    /// <param name="quizKey">The key of the quiz.</param>
    /// <param name="clientId">The anonymous client GUID; not <see cref="Guid.Empty"/>.</param>
    /// <param name="version">The version that the client answered, as it got it from <see cref="GetPublishedAsync"/>.</param>
    /// <param name="answers">A JSON object: the field key of a question to an option key, an array of option keys, or an integer.</param>
    /// <param name="complete">True when every question must have an answer (the last send); false to save a part.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result; an invalid send is a result, not an exception.</returns>
    public async Task<QuizSubmitResult> SubmitAsync(string quizKey, Guid clientId, int version, JsonElement answers, bool complete = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quizKey);
        var published = await store.GetPublishedAsync(quizKey, cancellationToken).ConfigureAwait(false);
        if (published is not { } p)
        {
            return new QuizSubmitResult(QuizSubmitStatus.NotPublished, null, []);
        }

        if (p.Snapshot.Version != version)
        {
            return new QuizSubmitResult(QuizSubmitStatus.VersionMismatch, p.Snapshot.Version, []);
        }

        var problems = new List<string>();
        if (clientId == Guid.Empty)
        {
            problems.Add("The client id is required.");
        }

        var json = answers.ValueKind == JsonValueKind.Undefined ? null : answers.GetRawText();
        if (json is null)
        {
            problems.Add("The answers are required.");
        }
        else
        {
            problems.AddRange(QuizAnswerValidator.Validate(p.Snapshot, json, complete));
        }

        if (problems.Count > 0)
        {
            return new QuizSubmitResult(QuizSubmitStatus.Invalid, p.Snapshot.Version, problems);
        }

        // The store checks again, in the unit of work that stores the session, that the quiz is still published
        // with this snapshot: an unpublish or a republish since the read above stores nothing.
        var outcome = await store.SaveSessionAsync(quizKey, p.SnapshotId, clientId, json!, complete, cancellationToken).ConfigureAwait(false);
        if (outcome != QuizSaveOutcome.Saved)
        {
            var current = outcome == QuizSaveOutcome.NotPublished ? null : await store.GetPublishedAsync(quizKey, cancellationToken).ConfigureAwait(false);
            return current is { } c
                ? new QuizSubmitResult(QuizSubmitStatus.VersionMismatch, c.Snapshot.Version, [])
                : new QuizSubmitResult(QuizSubmitStatus.NotPublished, null, []);
        }

        var set = new QuizAnswerSet(p.Snapshot.QuizKey, clientId, p.Snapshot.Version, complete, QuizAnswerReader.Read(p.Snapshot, answers));
        foreach (var handler in handlers)
        {
            await handler.HandleAsync(set, cancellationToken).ConfigureAwait(false);
        }

        return new QuizSubmitResult(QuizSubmitStatus.Accepted, p.Snapshot.Version, []);
    }

    /// <summary>
    /// The retention hook: deletes the sessions (and their answers) that were last updated before
    /// <paramref name="cutoff"/>. The module never deletes a session by itself; the host decides when and how often
    /// (for example from a scheduled job: <c>DeleteSessionsOlderThanAsync(now - 180 days)</c>).
    /// </summary>
    /// <param name="cutoff">Sessions with an update time before this are deleted.</param>
    /// <param name="quizKey">Limits the deletion to one quiz; null for all quizzes.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of deleted sessions.</returns>
    public Task<int> DeleteSessionsOlderThanAsync(DateTimeOffset cutoff, string? quizKey = null, CancellationToken cancellationToken = default) =>
        store.DeleteSessionsAsync(cutoff, quizKey, cancellationToken);

    /// <summary>Deletes the session of one client of a quiz (for example on a request to erase data).</summary>
    /// <param name="quizKey">The key of the quiz.</param>
    /// <param name="clientId">The client GUID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True when a session was deleted.</returns>
    public Task<bool> DeleteSessionAsync(string quizKey, Guid clientId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quizKey);
        return store.DeleteSessionAsync(quizKey, clientId, cancellationToken);
    }
}

/// <summary>Reads already validated answers into typed values.</summary>
internal static class QuizAnswerReader
{
    public static IReadOnlyList<QuizAnswer> Read(QuizSnapshot snapshot, JsonElement answers)
    {
        var result = new List<QuizAnswer>();
        foreach (var step in snapshot.Steps.Where(s => s.FieldKey is not null))
        {
            if (!answers.TryGetProperty(step.FieldKey!, out var value))
            {
                continue;
            }

            result.Add(step.Type switch
            {
                AdminQuizStep.SingleType => new QuizAnswer(step.FieldKey!, QuizAnswerKind.SingleChoice, [value.GetString()!], null),
                AdminQuizStep.MultiType => new QuizAnswer(step.FieldKey!, QuizAnswerKind.MultiChoice, [.. value.EnumerateArray().Select(e => e.GetString()!)], null),
                _ => new QuizAnswer(step.FieldKey!, QuizAnswerKind.Slider, [], value.GetInt32()),
            });
        }

        return result;
    }
}
