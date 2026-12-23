# 0021. Quiz module: steps, publish snapshots and anonymous answer sessions

- Status: ACCEPTED
- Date: 2026-12-23

## Context

Hosts want to show a short quiz or onboarding questionnaire to their app users and to read the
answers in the admin (epic #136). An admin builds the quiz, previews and publishes it; an app client
fetches it and sends the answers. The client is often not signed in. The module must follow the
rules of the other optional packages: ADR-0003 (own schema), ADR-0006 (module API), ADR-0012 (three
database providers) and ADR-0020 (1.x compatibility). This ADR covers version 0.1 of the module; the
admin pages, the delivery endpoint and the answers intake are separate issues of the epic.

## Options

1. **Where the data lives.**
   a. Tables in the core `AdminKitDbContext`, one migration in each provider package (the way of
   ADR-0014).
   b. A module `DbContext` with its own migrations: three more provider packages.
2. **How a published quiz is frozen.**
   a. Copy the draft into a JSON document that never changes (a snapshot, with a version number).
   b. Mark steps as published and forbid edits. Answers could then point to steps that changed or
   went away.
3. **Step model.**
   a. A linear list of typed steps (info, single choice, multiple choice, slider).
   b. A graph with branching rules. More power; the editor, the validator and the answers all get
   much harder.
4. **Who the answering client is.**
   a. Anonymous: the client makes a GUID and sends it with each answer.
   b. Only users that the host identifies. This needs a host contract before the first use.

## Decision

1a, 2a, 3a and 4a.

- **Module boundaries.** New package `AdminKit.Quiz`, a friend assembly of `AdminKit` with an exact
  version dependency (as `AdminKit.FeatureFlags`). The entities are internal types of the core model
  (tables `quizzes`, `quiz_steps`, `quiz_snapshots`, `quiz_sessions` in schema `admin`; the prefix
  `admin_` on SQLite); each provider package has the migration `QuizTables`. The package holds the
  rules, the store and the module. The module ID is `adminkit_quiz`, in the reserved prefix of
  ADR-0020, so the list of reserved IDs does not grow; the package assembly is the only one that may
  use it. Permissions: `adminkit_quiz.view` and `adminkit_quiz.manage`. The module adds no public API
  except `AddQuiz()`; every other type is internal until a host needs it.
- **Many quizzes.** A host has a list of quizzes, each with a unique lowercase key (the delivery
  endpoint will address a quiz by it) and a title.
- **Steps (0.1).** A quiz is an ordered list of steps. Types: `info` (a text), `single` (one
  option), `multi` (one or more options) and `slider` (a whole number from `min` to `max` in steps of
  `step`, with optional labels for the two ends). Options have a stable key; answers store the key,
  never the label, so a label can be corrected. Every question step has a required field key (the
  key of its answer, unique in the quiz, stable); an info step has none. Each step has an optional
  background image given as a URL (absolute http(s) or a path on the host); `AdminKit.Files` can
  make that URL, but the quiz does not depend on it. Limits: 100 steps, 20 options.
- **Lifecycle.** A quiz is in state `draft` or `published`. Draft steps are always editable. A
  publish validates the draft and writes a new row in `quiz_snapshots`: a JSON document of the whole
  quiz with the next version number (1, 2, ...). A snapshot never changes. State `published` means
  that one snapshot version is live (`published_version`); editing the draft later does not change
  what clients get, and the next publish makes the next version. An unpublish stops serving the live
  snapshot (state `draft`); snapshots and sessions stay. A change checks the row version that the
  caller read (optimistic concurrency), so two admins cannot overwrite each other.
- **Answer sessions.** A row in `quiz_sessions` has the quiz, the snapshot that the client saw, a
  client GUID (unique for a quiz), the times and the answers as a JSON object (field key to value).
  The answers are checked against that snapshot by `QuizAnswerValidator` before they are stored. The
  GUID is chosen by the client and proves nothing about who it is; hosts that need an identity use the
  host port below. There is one session for each quiz and client, over all versions. The session row
  references the snapshot that the client answered. A client that returns after a republish sends its
  answers again; the intake (a later issue) replaces the answers and sets the session to the new
  snapshot, so the row always says which version the stored answers belong to. The unique index is
  fixed for 1.x, so this is the rule.
- **Delete.** Only a quiz that was never published can be deleted (with its draft steps). A quiz that
  is or ever was published keeps its snapshots and sessions: the delete is refused with a conflict, and
  the admin unpublishes it instead.
- **Host port for answers.** The intake service (a later issue) will hand each stored answer set to a
  host interface (a port the host implements to read or forward the answers, for example into its
  own user profile). The 0.1 storage does not depend on it; the interface is added with the intake
  (`IQuizAnswersHandler`, see [docs/quiz.md](../quiz.md)), together with `QuizDelivery` (the published
  read model, the intake and the retention calls) and the opt-in `MapQuizEndpoints`.
- **Out of scope for 0.1:** branching and skip logic, localization of texts, A/B variants,
  analytics and reports, a step type beyond the four, required/optional per question (all questions
  are required for a complete session), and a file upload by the client.
- Storage forms: JSON documents are `jsonb` on PostgreSQL, `nvarchar(max)` with `ISJSON` on SQL
  Server and text with `json_valid` on SQLite. Keys use a binary collation on SQL Server.

## Consequences

- Each host gets four more tables in the AdminKit schema, also when it does not use the package
  (the same cost as ADR-0014). Schema changes only add (ADR-0020).
- The snapshot format has a `schemaVersion`; a later format change must keep reading version 1. A
  reader refuses a snapshot with an unknown version or a wrong shape with a clear error.
- The package is not packed yet (`IsPackable` is false) and the release does not publish it. It packs
  when the quiz epic (#136) completes, so its schema use is proven by the admin pages and the intake
  before 1.x freezes it. The provider migrations do ship with a release in the meantime; they only add
  tables, so ADR-0020 holds.
- Old snapshots and sessions are never removed by the module; a retention rule is a later decision.
- Without branching, a quiz is simple to edit, validate and analyze; adding branching later needs
  a new step property and a new `schemaVersion`.
- The module ID `adminkit_quiz` is less pretty than `quiz` but costs no reserved name.
