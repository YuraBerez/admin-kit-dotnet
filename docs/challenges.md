# Challenges module

`AdminKit.Challenges` lets a host offer a challenge to its app users: a program of days. Each day has a
lesson, a micro action (one small thing to do), a cheer, and an optional art key. An admin builds and
publishes the program; the host serves the published version to its clients. Decision:
[ADR-0023](adr/0023-challenges-module.md).

> **Status.** New in the next minor version. This page covers the storage, the admin pages with the day editor
> for each locale, and the published read model.

## Add the module

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddChallenges(o => o.Locales.Add("uk"));
```

`AddChallenges` takes an optional `ChallengeOptions` action. `Locales` lists the locale tags that the day
editor offers as tabs, besides the default locale of each program (for example `uk` or `pt-BR`). The list is
empty by default, so the editor shows only the default locale. A tag must be a locale tag such as `uk` or `pt-BR`,
and the list can hold at most 49 distinct tags: the default locale of a program is one more locale in each text,
and a text holds at most 50 locales. Tags in another case, such as `PT-br`, are the same tag as `pt-BR`.

The module needs the tables of the migration `ChallengeTables` (run `admin-kit migrate` or set
`ApplyMigrationsOnStart`). Each program has a lowercase key; the host uses the key to read the program.

## Admin pages

The module adds the menu group "Challenges". `/adminkit_challenges` lists the programs (search, create a draft,
delete a program that was never published). A new program has a title, a key and a default locale (`en` by
default); the key and the default locale cannot change later. `/adminkit_challenges/{id}` edits one program:
the title and the ordered days. For each day the editor has the lesson, the micro action, the cheer and the art
key, in the default locale. When `Locales` is set, the day has one tab for each configured locale besides the
default one, and each tab has the same four fields. "Save draft" stores the draft, "Publish" makes the next snapshot and "Unpublish"
stops serving the live one. A change that another admin made first is refused with a message. The pages need
`adminkit_challenges.view`, the controls need `adminkit_challenges.manage`, and every change is audited
(`adminkit_challenges.create`, `.save`, `.publish`, `.unpublish`, `.delete`).

Texts of other locales that exist in the data stay when a day is saved here. The editor shows a text that
is empty in a configured locale as the fallback text of the default locale, so the admin sees what will be published.

### Fallback at publish

The default locale is the source of truth. When a program is published, each text that is empty (or only
spaces) in a configured locale is filled with the text of the default locale. A text that the admin wrote in
that locale is kept as it is. The draft is not changed: only the snapshot holds the filled texts. A text in a locale
that is not configured is kept as it is.

A published fallback text is indistinguishable from a translation. The snapshot does not mark a filled text, so a
host cannot tell a copied default text from a text that a translator wrote. A host that needs the difference must
keep it in its own data.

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
locale is always there. The configured locales are there too, filled at publish as described above, so the host
picks the locale of the person and falls back to `defaultLocale` for a locale that is not in the text.
A property without a value is left out (a day has no `artKey` when none is set). Editing the draft never
changes this document; only a publish does.

```csharp
app.MapGet("/challenges/{key}", async (string key, ChallengeDelivery challenges, CancellationToken ct) =>
    await challenges.GetPublishedAsync(key, ct) is { } doc
        ? Results.Content(doc.Json, "application/json")
        : Results.NotFound());
```
