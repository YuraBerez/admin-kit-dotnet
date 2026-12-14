# 0019. Entity picker, entity link, implicit references and the unsaved-changes guard

- Status: ACCEPTED
- Date: 2026-12-14

## Context

A foreign key field of an entity form had a `MudAutocomplete` with a fixed list of 10 rows, no
paging, and no keyboard way to ask for more. A key whose target row is not found showed the raw
key. A host had to write `.Reference<TTarget>(...)` for each foreign key, or the admin saw a raw
key. A GUID, a date and a time were plain text boxes. A click on a link in a changed form lost the
changes without a question.

## Options

1. **Picker control.**
   a. `MudAutocomplete` with ARIA patches.
   b. A combobox that AdminKit renders itself (input, listbox, live region).
2. **Foreign key discovery.**
   a. Only an explicit `.Reference<TTarget>(...)`.
   b. Find the reference from the EF model, with `.NoReference()` as the opt-out.
3. **Date and time zone.**
   a. UTC in the form.
   b. The admin time zone of the data kit (`Dashboard.TimeZone`), stored as UTC.
4. **Unsaved changes.**
   a. A `Dirty` parameter that a parent sets, read by the guard.
   b. The guard keeps its own "released" state, and the form calls `Release()` before it navigates.

## Decision

1b. `MudAutocomplete` marks a "more items" row as a disabled item, so a keyboard user cannot ask for
the next page, and it has no live region. AdminKit renders the WAI-ARIA combobox pattern itself:
`role="combobox"` on the input, a `listbox` of `option` rows, `aria-activedescendant`, a "Show more"
option that the arrow keys reach, and a polite live region. The host gives one callback that takes
`AdminPickerRequest` (text, skip, take) and returns `AdminPickerPage`. A newer request cancels the
older one and the result of an older request is dropped (the rule of the data kit).

2b. A one-column foreign key of a plain property to another registered entity of the same context
that has a `Title` gets a reference with the title as display and search text. Every other case is
skipped without an error and the field stays a plain key: a composite foreign key, a shadow foreign
key (no property, so no field), a property of an owned type, a target that is not registered or has
no title, and a key of another type. A self-reference works (one level, no recursion). A cycle
between two entities works, because the display never follows a reference. An explicit
`.Reference<T>` wins. The start check E5 runs on an implicit reference too. This changes the list of
an existing host (a key becomes a name), so it is a minor change in the CHANGELOG, and
`.NoReference()` turns it off for a field.

3b. The data kit already shows dates in the admin zone, so the form shows and reads a date and time
in that zone and stores UTC. A time that a clock change skips is not a valid input. Filters and the
CSV export still use UTC.

4b. The form calls `Release()` on the guard component right before it navigates after a save. The
`Dirty` parameter of the parent can be stale at that moment, and it must not block the navigation of
the save. After a lost circuit, the page starts new: no form state and no guard remain, and the
reconnect banner of Blazor already tells the admin about the loss.

Permissions stay in the service, not in the control. Search needs `entities.<target>.read` and
the write permission of the owner entity, and it reads the target through its base scope. An admin
without the read permission of the target sees only the short key in the list, the detail page and
the form, with no search box. `AdminEntityLink` shows a link only to an admin who holds the read
permission, and never says whether the row exists.

The public API grows by five types (`AdminEntityPicker`, `AdminEntityLink`, `AdminPickerRequest`,
`AdminPickerPage`, `AdminPickerItem`) and one member (`NoReference()` on `AdminEntityField`). No
MudBlazor type is in a public member (ADR-0015).

## Consequences

- A host with a titled target needs no `.Reference` call for a plain foreign key.
- The host never has to return all rows of a large table: the list asks for 10 rows at a time.
- A host that wants the old look of a key adds `.NoReference()`.
- Discovery covers fields and the column with the same key. A column without a field stays a key.
- The new components follow ADR-0015 and ADR-0018: text from resx, `aria-*` built in, no script.
- `ConfirmExternalNavigation` of Blazor gives the browser prompt for a tab close, so no script and
  no change of the Content Security Policy are needed. The browser shows its own text.
