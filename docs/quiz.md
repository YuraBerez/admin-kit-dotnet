# Quiz module

`AdminKit.Quiz` lets a host show a short quiz or onboarding questionnaire to its app users and read the
answers. An admin builds and publishes the quiz; the host serves the published version to its clients and
receives their answers. Decision: [ADR-0021](adr/0021-quiz-module.md).

> **Status.** The package is not packed yet (`IsPackable` is false); it packs when the quiz epic (#136) completes.
> This page covers the storage, the delivery side (read model, answers intake, host port, retention and
> the endpoint helpers) and the admin pages.

## Add the module

```csharp
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString))
    .AddQuiz();
builder.Services.AddScoped<IQuizAnswersHandler, ProfileAnswersHandler>();   // optional, see "Receive the answers"

var app = builder.Build();
app.MapQuizEndpoints("/quiz").RequireAuthorization();   // optional, see "Endpoints"
```

The module needs the tables of the migration `QuizTables` (run `admin-kit migrate` or set
`ApplyMigrationsOnStart`). Each quiz has a lowercase key; the key is in the URL of the client endpoints.

## Admin pages

The module adds the menu entry "Quizzes". `/adminkit_quiz` lists the quizzes (search, create a draft, delete a
quiz that was never published). `/adminkit_quiz/{id}` edits one: the title, the ordered steps (info text,
choice, slider), the field key and the background image URL. "Save draft" stores the draft, "Publish" makes the
next snapshot and "Unpublish" stops serving the live one. A change that another admin made first is refused with
a message. The pages need `adminkit_quiz.view`, the controls need `adminkit_quiz.manage`, and every change is
audited (`adminkit_quiz.create`, `.save`, `.publish`, `.unpublish`, `.delete`).

## Published quiz (read model)

`QuizDelivery.GetPublishedAsync(key)` returns the live version of a quiz as a `QuizPublishedDocument`
(`QuizKey`, `Version`, `Json`), or `null` when the quiz does not exist or is not published. `Json` is the
snapshot of ADR-0021, ready to serve as `application/json`:

```json
{
  "schemaVersion": 1,
  "quizKey": "onboarding",
  "title": "Onboarding",
  "version": 3,
  "steps": [
    { "type": "info", "title": "Welcome", "text": "...", "backgroundImageUrl": "https://example.com/bg.png" },
    { "type": "single", "fieldKey": "plan", "title": "Plan?", "options": [{ "key": "free", "label": "Free" }] },
    { "type": "multi", "fieldKey": "topics", "title": "Topics?", "options": [{ "key": "a", "label": "A" }] },
    { "type": "slider", "fieldKey": "level", "title": "Level?", "slider": { "min": 0, "max": 10, "step": 5, "minLabel": "Low", "maxLabel": "High" } }
  ]
}
```

The steps are in display order. A property without a value is left out (an info step has no `fieldKey`).
A client keeps `version` and sends it back with its answers. Editing the draft never changes this document;
only a publish does.

## Answers intake

`QuizDelivery.SubmitAsync(key, clientId, version, answers, complete)` checks and stores the answers of one
client. `clientId` is a GUID that the client makes once and keeps; it proves nothing about who the client is.
`answers` is a JSON object that maps the `fieldKey` of a question to its value: an option key (`single`), an
array of different option keys (`multi`) or a whole number on the slider grid (`slider`). The result is a
`QuizSubmitResult`; an unwelcome case is a result, not an exception:

| `Status` | Meaning | Stored |
|---|---|---|
| `Accepted` | The answers are valid | yes |
| `NotPublished` | The quiz does not exist or is not published | no |
| `VersionMismatch` | `version` is not the published one; `PublishedVersion` has it, and the client fetches the quiz again | no |
| `Invalid` | Unknown field or option, a wrong value, a missing question (when `complete`), bad JSON, an empty client id; `Problems` lists them | no |

`complete` is `true` for the last send (every question needs an answer) and `false` to save a part. A client
that sends again (same quiz and client id) **replaces** its answers; the session is set to the version of the
new send, so the stored answers always belong to one version (ADR-0021). The table keeps one session for each
quiz and client.

A partial send (`complete: false`) after a complete one also replaces the answers, and it **clears the completion
time**: by the replace rule the session is no longer complete until the client sends a complete set again. The
module keeps no history of an earlier completion. If your host must remember that a client once finished, record it
in your own `IQuizAnswersHandler`.

The store checks, in the same unit of work that writes the session, that the quiz is still published and that the
answered version is still the live one. An unpublish or a republish between the read and the write stores nothing
and the result is `NotPublished` or `VersionMismatch`.

## Receive the answers (host port)

Implement `IQuizAnswersHandler` and register it (`AddScoped`, `AddSingleton`, ...). After the answers are stored,
every registered handler gets a `QuizAnswerSet`: `QuizKey`, `ClientId`, `Version`, `Complete` and the typed
`Answers` (`FieldKey`, `Kind`, `Choices` as option keys, `Number` for a slider), in the order of the steps. Map them
to your own domain here, for example into a user profile at registration:

```csharp
sealed class ProfileAnswersHandler(AppDb db) : IQuizAnswersHandler
{
    public async Task HandleAsync(QuizAnswerSet answers, CancellationToken cancellationToken)
    {
        // Idempotent: a client may send again, and a handler failure does not undo the stored answers.
    }
}
```

The handler runs in the request of the client, after the storage. An exception is not caught, so the request fails
while the answers stay stored (the endpoint and a direct call commit the storage in its own unit of work first); keep
the handler idempotent and fast. This changes when the host calls `SubmitAsync` inside its own `AdminUnitOfWork`: the
storage then joins that unit, and a thrown handler **rolls back the stored answers** with everything else in it.

## Retention

The module never deletes a session by itself. The host decides, and calls:

```csharp
await delivery.DeleteSessionsOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-180));          // all quizzes
await delivery.DeleteSessionsOlderThanAsync(cutoff, "onboarding");                         // one quiz
await delivery.DeleteSessionAsync("onboarding", clientId);                                 // one client (erasure request)
```

`DeleteSessionsOlderThanAsync` deletes the sessions whose last update is before the cutoff and returns the count.
Call it from your own scheduled job. Snapshots are not deleted. The deletion covers the module's sessions only: data
that a handler copied into the host's own domain (a profile, a CRM record, a log) is not erased, and the host must
delete it itself, for example on an erasure request.

## Endpoints

`MapQuizEndpoints(prefix = "/quiz")` is opt-in. It maps, under the prefix:

| Request | Result |
|---|---|
| `GET {prefix}/{quizKey}` | `200` with the document above (`application/json`); `404` when not published |
| `POST {prefix}/{quizKey}/answers` with `{ "clientId": "<guid>", "version": 3, "answers": { "plan": "free" }, "complete": true }` | `200 { "version": 3, "complete": true }`; `404`; `409 { "publishedVersion": 4 }` (fetch the quiz again); `400 { "problems": ["..."] }` |

**Authorization is the host's decision.** The endpoints are open (no `RequireAuthorization`) until you add a policy to the
returned route group: `.RequireAuthorization()`, `.RequireRateLimiting("quiz")`, CORS and so on. Quiz clients are often
anonymous, so rate limit the answers endpoint. The answers document is limited to 64 KiB, but that check runs after the body is bound, so also set a request-size limit in the host (for example Kestrel `MaxRequestBodySize`, or `RequestSizeLimit` on the group). Response caching is yours too
(`Cache-Control`, a CDN); the module sets no header. A host that wants other routes or status codes uses `QuizDelivery`
directly.
