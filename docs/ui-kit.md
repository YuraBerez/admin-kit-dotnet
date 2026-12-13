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

## Menu and layout

Every menu entry has an icon; an entry that gives none gets a default one. A group title is a plain
label (all groups stay open). The filter field at the top of the menu (Ctrl+K) matches entry and group
titles. Under 960 px the drawer is an overlay that starts closed and closes after a click on an entry;
under 600 px the sign-out link is in the drawer. The first link of each page is "Skip to content".
The 404 and access-denied pages have a "Go to the dashboard" button.
