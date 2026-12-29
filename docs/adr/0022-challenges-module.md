# 0022. Challenges module: programs of days, localizable texts and publish snapshots

- Status: ACCEPTED
- Date: 2026-12-29

## Context

Hosts want to offer a challenge to their app users: a program of days. Each day has a short lesson,
one small action (a micro action) and a cheer for the person who did it, and sometimes a picture. An
admin builds the program, publishes it, and the host serves the published version to its clients. The
texts must reach people in more than one language. The module follows the rules of the other optional
packages: ADR-0003 (own schema), ADR-0006 (module API), ADR-0012 (three database providers) and ADR-0020
(1.x compatibility). It mirrors the quiz module of ADR-0021. This ADR covers the storage, the
publish lifecycle, the read model for the host and the basic admin pages. The editor of the texts for
each locale (locale tabs) is a later issue and builds on this model.

## Options

1. **Where the data lives.**
   a. Tables in the core `AdminKitDbContext`, one migration in each provider package (ADR-0014, ADR-0021).
   b. A module `DbContext` with its own migrations: three more provider packages.
2. **How a published program is frozen.**
   a. Copy the draft into a JSON document that never changes (a snapshot with a version number).
   b. Mark days as published and forbid edits.
3. **How texts are kept for many locales.**
   a. Each text is a map from a locale tag to the text, inside the day. The program has a default locale.
   b. One row for each day and locale. More joins, and a day can be half translated without a rule.
   c. Texts in the default language only; the host translates. The model would change later.
4. **Who counts the days.**
   a. The place of the day in the list is the day number.
   b. A stored day number with gaps. More states to validate; no use is known.

## Decision

1a, 2a, 3a and 4a.

- **Module boundaries.** New package `AdminKit.Challenges`, a friend assembly of `AdminKit` with an exact
  version dependency (as `AdminKit.Quiz`). The entities are internal types of the core model (tables
  `challenge_programs`, `challenge_days`, `challenge_snapshots` in schema `admin`; the prefix `admin_` on
  SQLite). Each provider package has the migration `ChallengeTables`. The module ID is `adminkit_challenges`,
  in the reserved prefix of ADR-0020, so the list of reserved IDs does not grow. Permissions:
  `adminkit_challenges.view` and `adminkit_challenges.manage`. Both go to the built-in Admin role, and
  neither is sensitive, as for the quiz module: the module holds content, not personal data or secrets.
  The public API is `AddChallenges()`, `ChallengeDelivery` and its two result records; every other type is internal.
- **Programs.** A host has a list of programs, each with a unique lowercase key, a title for the admin and a
  default locale (a tag such as `en` or `pt-BR`). The default locale is chosen when the program is created
  and does not change, because every text of every day must have it.
- **Days.** A program is an ordered list of at most 366 days. The number of a day is its place plus one. A day
  has a lesson (up to 4000 characters), a micro action and a cheer (up to 500 characters each), and an
  optional art key (a lowercase slug of up to 64 characters). The host maps the art key to an image; the
  module stores no image and has no dependency on `AdminKit.Files`.
- **Localizable texts.** The lesson, the micro action and the cheer are each a map from a locale tag to the
  text. The default locale of the program must be in each map and must not be empty. Other locales are
  optional and checked for the tag shape and the length only. The storage keeps the maps as they are, so a
  translation that the basic editor does not show is never lost when a day is saved.
- **Lifecycle.** A program is in state `draft` or `published`. Draft days are always editable. A publish
  validates the draft and writes a new row in `challenge_snapshots`: a JSON document of the whole program
  with the next version number (1, 2, ...). A snapshot never changes. State `published` means that one
  snapshot version is live; editing the draft later does not change what clients get. An unpublish stops
  serving the live snapshot (state `draft`); the snapshots stay. A program needs at least one day to be
  published. A change checks the row version that the caller read (optimistic concurrency), so two admins
  cannot overwrite each other.
- **Delete.** Only a program that was never published can be deleted, with its draft days. A program that is
  or ever was published keeps its snapshots: the delete is refused with a conflict.
- **Read model for the host.** `ChallengeDelivery.GetPublishedAsync(programKey)` returns the live snapshot as
  a JSON document (`ChallengePublishedDocument`), and `ListPublishedAsync()` lists the published programs.
  The host picks the locale: the document has every locale, and the host falls back to `defaultLocale`.
  The module adds no endpoint in this version; a host serves the document itself.
- **Snapshot format.** The snapshot has a `schemaVersion` (1). A reader refuses an unknown version or a wrong
  shape with a clear error. A later format change must keep reading version 1.
- **Admin pages.** A list of programs (create, delete a never published program) and an editor with the title,
  the days (add, edit, move, delete) and save, publish and unpublish. This editor changes the texts of the
  default locale. Every change is audited (`adminkit_challenges.create`, `.save`, `.publish`, `.unpublish`,
  `.delete`).
- **Out of scope for this version:** the editor for other locales, answers or progress of the people who take
  the challenge, reminders and notifications, a delivery endpoint, and images.
- Storage forms: JSON documents are `jsonb` on PostgreSQL, `nvarchar(max)` with `ISJSON` on SQL Server and
  text with `json_valid` on SQLite. Keys use a binary collation on SQL Server.

## Consequences

- Each host gets three more tables in the AdminKit schema, also when it does not use the package (the same
  cost as ADR-0014 and ADR-0021). Schema changes only add (ADR-0020).
- The module is in the same state as the quiz module before its first release: it ships with the next minor
  version, together with the provider migrations, which only add tables.
- The locale maps cost some space for each extra locale, but a day stays one row and a snapshot is one
  document that a client can read in full.
- Progress of people (who finished which day) is not stored here. A later issue can add it with a new table
  and a new decision.
- The module ID `adminkit_challenges` is less pretty than `challenges` but costs no reserved name.
