# UI kit

Shared parts for the pages of a module. They keep one look in all modules, and they have no
MudBlazor type in their public API. The decision is in
[ADR-0015](adr/0015-ui-kit-wrappers.md). A sample page is `samples/AdminKit.Sample.Module/UiKitPage.razor`.

## Buttons: `AdminButton`

```razor
<AdminButton Kind="AdminButtonKind.Primary" OnClick="SaveAsync">Save</AdminButton>
<AdminButton Kind="AdminButtonKind.Quiet" Href="orders">Cancel</AdminButton>
```

| Kind | Look | Use it for |
|---|---|---|
| `Primary` | filled, brand colour | the main action of a view. One for each view |
| `Secondary` | outlined, neutral border | every other action (default) |
| `Danger` | filled, error colour | the confirm button of a destructive dialog, and a delete row action |
| `Quiet` | text only | cancel and low-risk links |

A disabled button has a muted fill, a dashed border and the not-allowed cursor. Parameters:
`Kind`, `Icon` (a Material icon), `Href`, `Disabled`, `OnClick`, `ChildContent`.

## Confirm dialog: `AdminConfirmDialog`

Inject the scoped service and await the answer:

```csharp
if (await Confirm.ConfirmAsync("Delete the order", "The order is deleted for good.", "Delete", destructive: true))
{
    // delete
}
```

It returns `false` for cancel, Escape and a click outside. `destructive: true` gives the confirm
button the `Danger` look. `cancelText` defaults to "Cancel". A cancelled `CancellationToken`
closes the dialog and throws `OperationCanceledException`.

## Toast: `AdminToast`

`Success`, `Info`, `Warning` and `Error(message, reference)`. The same text shows once at a time.
An error stays until the admin closes it. Never pass exception text.

## State view: `AdminStateView`

```razor
<AdminStateView State="_state" EmptyText="No orders yet." EmptyAction="Add an order" EmptyHref="orders/new"
                ErrorText="Could not load the orders." Reference="@_reference" OnRetry="LoadAsync">
  <OrdersTable />
</AdminStateView>
```

`State` is `Ready` (shows the child content), `Loading`, `Empty` or `Error`. "Try again" shows
only when `OnRetry` has a delegate.

## Page and error boundary

`AdminPage` has `BackHref` and `BackLabel` for a back link above the title. An unhandled error in a
page shows the error view with the correlation ID, a "Try again" button that shows the page again,
and a link to the dashboard. The exception is in the log with the same ID. A denied action
(`AdminForbiddenException`) keeps its own message.

## Form kit

```razor
<AdminFormSection Title="Shipping" Help="When the order goes out." Columns="2">
  <ChildContent>
    <AdminDateField Label="Ship on" @bind-Value="_shipOn" Min="DateOnly.FromDateTime(DateTime.Today)" />
    <AdminImagePicker @bind-Value="_label" />
  </ChildContent>
  <Footer>@_errors</Footer>
</AdminFormSection>
<AdminFormActions PrimaryText="Ship the order" OnPrimary="ShipAsync" CancelHref="orders" Sticky="true"
                  Busy="_busy" DisabledReason="@(_shipOn is null ? "Choose a ship date first." : null)" />
```

| Component | Parameters |
|---|---|
| `AdminFormSection` | `Title`, `Help`, `Columns` (1 or 2; one column under 600 px), `ChildContent`, `Footer` |
| `AdminFormActions` | `PrimaryText`, `PrimaryKind`, `OnPrimary`, `CancelText`, `CancelHref`, `OnCancel`, `Busy`, `DisabledReason`, `Sticky` |
| `AdminFileInput` | `Multiple`, `Accept`, `MaxFileSize` (5 MiB), `MaxFiles` (10), `OnFiles`, `OnRejected`, `Disabled`, `DropText`, `HintText`, `ShowResult`, `Reset()` |
| `AdminImagePicker` | `Value`, `ValueChanged`, `Accept` (PNG, JPEG, WebP), `MaxFileSize`, `PreviewMaxBytes` (1 MiB maximum), `OnRejected`, `Disabled` |
| `AdminDateField` | `Value` (`DateOnly?`), `ValueChanged`, `Label`, `Min`, `Max`, `Required`, `HelperText`, `Disabled` |

Rules:

- A disabled primary button always shows why. `DisabledReason` disables the button and shows the
  text under the bar. `Busy` shows a spinner on the primary button and disables only that button.
  `Sticky` keeps the bar at the bottom of the screen, under the drawer.
- Under a section, a field has its label above the control and its help under it.
- `AdminFileInput` shows the limits, announces the result in an `aria-live` line and works with
  Tab, Enter, Space and a drop. `OnRejected` runs first with the files that were not accepted
  (`TooLarge`, `WrongType`, `TooMany`); `OnFiles` runs once for each selection, with an empty list
  when no file passed. Call `Reset()` to let the admin select the same file again.
- `AdminSelectedFile` has `Name`, `Size`, `ContentType` and `OpenAsync`. `OpenAsync` is the only way
  to read the file. It checks the size limit of the input again, so a file that the browser
  reported with a wrong size is stopped when the stream is read. No bytes travel to the server
  before the host reads the stream.
- **The host verifies the file.** The name, the size and the media type come from the browser. The
  type check of the kit uses the media type and the extension, so it is a filter for the admin and
  not a security check. Before the host stores or serves a file, it must read the first bytes
  (the file signature), check the real size while it reads, and make its own storage name.
- `AdminImagePicker` shows a preview only for a file of at most 1 MiB, and only when its first bytes
  are PNG, JPEG or WebP. The preview is a `data:` URL that the circuit holds. It is never
  uploaded and is dropped on Remove. The shell Content Security Policy needs no change for it.
  A larger file shows its name and size only.
- `AdminDateField` shows the date as `yyyy-MM-dd` and uses the admin culture for month and day names.
  A time field is not part of the kit yet.

Layout tokens in `adminkit.css`: `--adminkit-space-1` to `--adminkit-space-6` (0.25 to 2 rem) and the
classes `adminkit-stack` (column, 1 rem gap), `adminkit-row` (wrapping row, 0.5 rem gap),
`adminkit-row-tight`, `adminkit-grid-2` (two columns, one under 600 px), `adminkit-list-row`,
`adminkit-break-all`, `adminkit-break-word`, `adminkit-pre-wrap`, `adminkit-mono`. A module page uses
these classes and sets no `style` attribute; a test fails when a `.razor` file in `src` has one
(`AdminTrendChart` keeps its data-driven height).

## Menu and layout

Every menu entry has an icon; an entry that gives none gets a default one. A group title is a plain
label (all groups stay open). The filter field at the top of the menu (Ctrl+K) matches entry and group
titles. Under 960 px the drawer is an overlay that starts closed and closes after a click on an entry;
under 600 px the sign-out link is in the drawer. The first link of each page is "Skip to content".
The 404 and access-denied pages have a "Go to the dashboard" button.
