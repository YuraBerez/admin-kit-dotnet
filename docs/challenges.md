# Challenges module

`AdminKit.Challenges` lets a host offer a challenge to its app users: a program of days. Each day has a
lesson, a micro action (one small thing to do), a cheer, and an optional art key. An admin builds and
publishes the program; the host serves the published version to its clients. Decision:
[ADR-0023](adr/0023-challenges-module.md).

> **Status.** New in the next minor version. This page covers the storage, the admin pages and the published
> read model. The editor for the texts of other locales follows.

## Add the module

```csharp
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString))
    .AddChallenges();
```

The module needs the tables of the migration `ChallengeTables` (run `admin-kit migrate` or set
`ApplyMigrationsOnStart`). Each program has a lowercase key; the host uses the key to read the program.

## Admin pages

The module adds the menu group "Challenges". `/adminkit_challenges` lists the programs (search, create a draft,
delete a program that was never published). A new program has a title, a key and a default locale (`en` by
default); the key and the default locale cannot change later. `/adminkit_challenges/{id}` edits one program:
the title and the ordered days. For each day the editor has the lesson, the micro action, the cheer and the art
key, in the default locale. "Save draft" stores the draft, "Publish" makes the next snapshot and "Unpublish"
stops serving the live one. A change that another admin made first is refused with a message. The pages need
`adminkit_challenges.view`, the controls need `adminkit_challenges.manage`, and every change is audited
(`adminkit_challenges.create`, `.save`, `.publish`, `.unpublish`, `.delete`).

Texts of other locales that exist in the data stay when a day is saved here.

## Published program (read model)

Inject `ChallengeDelivery`. `GetPublishedAsync(key)` returns the live version of a program as a
`ChallengePublishedDocument` (`ProgramKey`, `Version`, `Json`), or `null` when the program does not exist or is
not published. `ListPublishedAsync()` returns one `ChallengePublishedInfo` for each published program. `Json` is
the snapshot, ready to serve as `application/json`:

```json
{
  "schemaVersion": 1,
  "programKey": "morning",
  "title": "Morning routine",
  "defaultLocale": "en",
  "version": 3,
  "days": [
    {
      "lesson": { "en": "Light helps you wake up.", "uk": "Світло допомагає прокинутися." },
      "microAction": { "en": "Open a window.", "uk": "Відчини вікно." },
      "cheer": { "en": "Well done.", "uk": "Молодець." },
      "artKey": "sunrise"
    }
  ]
}
```

The days are in order; day 1 is first. Each text is an object from a locale tag to the text, and the default
locale is always there, so the host picks the locale of the person and falls back to `defaultLocale`.
A property without a value is left out (a day has no `artKey` when none is set). Editing the draft never
changes this document; only a publish does.

```csharp
app.MapGet("/challenges/{key}", async (string key, ChallengeDelivery challenges, CancellationToken ct) =>
    await challenges.GetPublishedAsync(key, ct) is { } doc
        ? Results.Content(doc.Json, "application/json")
        : Results.NotFound());
```
