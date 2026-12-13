# 0015. UI kit wrappers: confirm dialog, toast, state view and button

- Status: ACCEPTED
- Date: 2026-12-13

## Context

The shell had no dialog provider and no snackbar provider. Each module built its own confirm
panel, its own loading and empty text and its own error alert. Each page chose the variant and the
colour of its buttons, so "Remove" was outlined in one page and filled in another. An error in a
page showed a fixed text, with no way to retry and no ID that support can look up. A host module
cannot use a MudBlazor type in its public API (ADR-0002, ADR-0010), and the public API is a
contract (ADR-0009), so the shape of these wrappers is hard to change after the first release.

## Options

1. **Confirm dialog.**
   a. A component that each page puts in its markup and shows with a flag.
   b. A scoped service with one awaited call. A page needs no markup and no state flag.
2. **Toast.**
   a. Expose `ISnackbar` to the host. This puts a MudBlazor type in the public API.
   b. A scoped service with one method for each severity.
3. **Button.**
   a. Document the rules only.
   b. A component with four kinds, so a page cannot choose a colour.
4. **Error view.**
   a. Show exception text for faster debugging.
   b. Show a fixed text and a reference ID (the correlation ID), and log the exception with that ID.

## Decision

1. Option b: `AdminConfirmDialog.ConfirmAsync(title, message, confirmText, destructive, cancelText, ct)`
   returns `true` only when the admin confirms. Cancel, Escape and a click outside return `false`.
   The dialog content is an internal C# component, so it is not part of the public API.
2. Option b: `AdminToast` with `Success`, `Info`, `Warning` and `Error`. The same text shows once at
   a time. An error stays until the admin closes it and can carry a reference ID.
3. Option b: `AdminButton` with `AdminButtonKind` `Primary` (filled, one for each view),
   `Secondary` (outlined), `Danger` (filled error, only in a confirm dialog and for a delete row
   action) and `Quiet` (text). A disabled button has a muted fill, a dashed border and the
   not-allowed cursor.
4. Option b: `AdminStateView` shows `Ready`, `Loading`, `Empty` or `Error`. The layout error
   content uses it with the correlation ID, a "Try again" button that recovers the error boundary
   and a link to the dashboard. The layout logs the exception once with the same ID.
5. The layout renders `MudDialogProvider` and `MudSnackbarProvider`. The services are scoped and
   registered by `AddAdminKit`.
6. The theme keeps the label of each filled button at 4.5:1 against its fill at rest and on hover,
   in light and dark mode. A unit test checks this for 20 host colours. A browser test checks the
   rendered result.

## Consequences

- A module gets one confirm, one toast and one state view with no MudBlazor type in its code.
- A change of a look is one change in the kit, not one in each page.
- The public API grows by four types, two enums and two parameters of `AdminPage`. Removing one
  later is a breaking change.
- A page that needs a button look outside the four kinds cannot get it from `AdminButton`. That is
  intended; add a kind to the kit instead.
- The error view never shows exception text. Support finds the cause from the reference ID in the log.

See [ui-kit.md](../ui-kit.md) for the usage and the button rules.

## Addendum: form kit

`AdminFormSection`, `AdminFormActions`, `AdminFileInput`, `AdminImagePicker` and `AdminDateField`
follow the same rules: no MudBlazor type and no `IBrowserFile` in a public member, text from
`AdminKitStrings.resx` with a parameter that overrides it, `aria-*` built in.

- `AdminSelectedFile` and `AdminFileRejection` are public so a host can handle a selection. A file
  can only be read through `AdminSelectedFile.OpenAsync`, which applies `MaxFileSize` again. The
  type check is a filter for the admin; the host checks the file signature (see `docs/ui-kit.md`).
- The image preview is a server-side `data:` URL, limited to 1 MiB for each file. The alternative,
  an object URL made in the browser, needs `blob:` in `img-src` and a script under the shell nonce.
  That is a CSP change for a small gain, so it is not done. Reopen it if the memory of the circuit
  becomes a problem.
- `AdminDateField` is public from the start (the sample page uses it). `AdminButton` accepts extra
  attributes, so a bar can link its button to a reason text with `aria-describedby`.
