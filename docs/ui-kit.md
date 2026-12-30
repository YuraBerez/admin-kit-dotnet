# UI kit

Shared parts for the pages of a module. They keep one look in all modules, and they have no
MudBlazor type in their public API. The decision is in
[ADR-0015](adr/0015-ui-kit-wrappers.md). A sample page is `samples/AdminKit.Sample.Module/UiKitPage.razor`. The test
`UiKitBaselineTests` takes screenshots of it (light and dark, 360 and 1280 px, into `artifacts/uikit/`) and
checks it with axe against `tests/AdminKit.IntegrationTests/Baselines/uikit-axe.txt`. After a change that
fixes or adds a violation, run it with `ADMINKIT_UPDATE_BASELINE=1` and commit the file. The test
`AxeEveryPageTests` does the same for every admin page (light and dark, 1280 and 360 px) against
`Baselines/axe-pages.txt`, which is empty when no violation remains.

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

A disabled button has a quiet fill, a plain border and the not-allowed cursor. Every button is 2.75 rem tall, as a text input. Parameters:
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
only when `OnRetry` has a delegate. `Loading` shows a skeleton (`role="status"`). `Empty` shows an
icon (`EmptyIcon`, an inbox by default), the text, a primary link from `EmptyAction` and `EmptyHref`,
and the `EmptyActionContent` slot for a next step that is not a link.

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
  The entity form has its own time input (`InputType.Time`); a time field is not part of the kit yet.

Colour, radius, font size, shadow and focus ring are `--adminkit-*` tokens generated from `AdminTheme`
([ADR-0022](adr/0022-visual-language-tokens.md)); the stylesheet and the module pages read them and
never write a colour literal. There is one focus ring (`--adminkit-focus-ring`, one rule at the top
of the stylesheet) and one shadow rule: surfaces are flat, only menus, popovers and dialogs are raised.

Layout tokens in `adminkit.css`: `--adminkit-space-1` to `--adminkit-space-6` (0.25 to 2 rem) and the
classes `adminkit-stack` (column, 1 rem gap), `adminkit-row` (wrapping row, 0.5 rem gap),
`adminkit-row-tight`, `adminkit-grid-2` (two columns, one under 600 px), `adminkit-list-row`,
`adminkit-break-all`, `adminkit-break-word`, `adminkit-pre-wrap`, `adminkit-mono`. A module page uses
these classes and sets no `style` attribute; a test fails when a `.razor` file in `src` has one
(`AdminTrendChart` keeps its data-driven height).

## Entity picker and link

[ADR-0019](adr/0019-entity-picker.md). `AdminEntityPicker` is a search select for one row of a large
table. The host gives one callback; the list asks for one page at a time (10 rows, at most
`AdminPickerRequest.MaxTake`) and has a "Show more" option.

```razor
<AdminEntityPicker Label="Customer" @bind-Value="_customerId" SelectedText="@_customerName" Search="SearchCustomers" />
```

```csharp
private Task<AdminPickerPage> SearchCustomers(AdminPickerRequest request, CancellationToken ct) =>
    customers.PageAsync(request.Text, request.Skip, request.Take, ct);   // returns AdminPickerPage(items, hasMore)
```

- `Value` is the key as invariant text. `SelectedText` is the text of the current row, from the caller; without
  it the input shows the key. After the admin chooses a row, the picker shows the text of that row.
- `Search` gets `Text` (trimmed, at most 200 characters, null for no text), `Skip` and `Take`. A newer request
  cancels the older one (the token) and the result of an older request is dropped. A callback that throws shows
  "could not load" in the list; the form stays usable. The picker is not a guard: the host checks the
  permission in its own callback. The entity form uses the entity service, which checks it.
- It follows the WAI-ARIA combobox pattern: `role="combobox"` on the input, a `listbox` of `option` rows,
  `aria-activedescendant`, `aria-expanded`, `aria-controls`. Arrow keys move, Enter chooses, Escape closes and keeps
  the text, Tab leaves. A polite live region says how many results there are. The clear button has a label.
- `Label`, `Required`, `Disabled`, `HelperText` and `Error` (a text, which also marks the input invalid).

`AdminEntityLink` shows a link to the detail page of a row of a registered entity:

```razor
<AdminEntityLink EntityKey="customer" Id="@order.CustomerId.ToString()" Text="@order.CustomerName" />
```

An admin who holds `entities.<key>.read` sees the link. Any other admin sees only the short ID (the first 8
characters), never `Text`, and never a sign that the row exists. The page of the link checks the permission again.
A key of an entity that is not registered is not supported: show plain text.

## Data kit

[ADR-0018](adr/0018-data-kit.md). Lists use one table, one pager and a few display parts. The kit never
loads all rows: the host gives one callback and the table asks for one page.

```razor
<AdminDataTable TItem="Order" Caption="Orders" Searchable="true" Load="LoadAsync" RowKey="o => o.Id">
  <Columns>
    <AdminColumn TItem="Order" Title="Number" Key="number" RowHeader="true" Value="o => o.Number" />
    <AdminColumn TItem="Order" Title="Status"><Cell><AdminStatusChip Text="@context.Status" Tone="AdminStatusTone.Success" /></Cell></AdminColumn>
    <AdminColumn TItem="Order" Title="Created" Priority="AdminColumnPriority.Low" Value="o => Format.DateTime(o.CreatedAt)" />
  </Columns>
  <RowActions Context="o"><AdminButton Kind="AdminButtonKind.Quiet" aria-label="@($"Delete {o.Number}")">Delete</AdminButton></RowActions>
</AdminDataTable>
```

- **The callback.** `Load` gets an `AdminDataRequest` (`Page` from 1, `PageSize` up to 100, `SortKey`,
  `Descending`, `Search` of at most 200 characters, `Cursor`) and a token, and returns an
  `AdminDataPage<T>` (`Items`, `TotalCount`, `HasNext`, `NextCursor`, `PreviousCursor`). Both types are
  init-only records, so a later member is not a breaking change. The table cancels a request that a
  newer one replaces and drops the result of an older request (the last request wins). Nothing runs
  after the table is disposed. An exception shows the error state with a reference ID and "Try again";
  the exception goes to the log, never to the page. The old rows stay on the screen, with
  `aria-busy="true"` and a progress bar, while a page loads.
- **Offset or cursor.** A host that fills `TotalCount` pages by number and the pager says "1-25 of
  120". A host that leaves `TotalCount` null (a keyset list such as the audit log) fills `NextCursor`:
  the cursor is opaque and the table never reads it. The table keeps a stack of the cursors it used,
  so Back works for a forward-only host. A host that can page backward cheaply sets `PreviousCursor`,
  and it wins over the stack. Back is disabled on the first page. A change of sort, search or page size
  returns to the first page and clears the stack. A cursor that the host rejects shows the error
  state, and "Try again" starts from the first page. A page beyond the last one after a delete goes
  back to the last page.
- **Search and sort.** The search box waits 300 ms after the last key. A column with a `Key` sorts:
  ascending, descending, then no sort. The header is a button inside `th` with `aria-sort`.
- **Columns.** `AdminColumn` sets `Title`, `Key`, `Value` (text, with `Truncate`: a longer text is cut
  and the full text is in a tooltip on a focusable wrapper) or `Cell` (markup), `Priority` and
  `RowHeader` (first cell is `th scope="row"`). `Low` priority columns hide under 600 px and come back
  in card mode.
- **Card mode.** In a box narrower than 480 px (a container query, no script) each row is a card with
  the column title before each value. The markup stays a table with explicit `role` values, and the
  header row stays in the accessibility tree, hidden with the clip pattern, so a screen reader reads each
  column name for each cell. The title before a value is CSS content with an empty alternative text.
- **One look, density, sticky header.** The data table and the simple tables of the pages share the
  `--adminkit-table-*` tokens: a header on the surface in the text colour, a hover row, wrapping long
  text. `Density="AdminDataTableDensity.Compact"` lowers the row padding for a long list, and
  `StickyHeader="true"` keeps the header at the top of a box of limited height
  (`--adminkit-table-sticky-height`). In card mode the sticky box has no height limit and the header does not stick.
- **Row actions.** Give each action a name that says the row: "Delete ORD-0001", not "Delete".
- `AdminPager` is public, so a list that is not a table can use it (`Page`, `PageSize`, `PageSizes`,
  `TotalCount`, `RowCount`, `HasNext`, `HasPrevious`, `Mode`, callbacks).
- `AdminStatusChip` is an icon and a text, never colour only, in four tones (`Success`, `Warning`,
  `Error`, `Neutral`). Pass a translated text.
- `AdminId` shows the first 8 characters of an ID, the full ID in a tooltip and a copy button. The
  copy uses `navigator.clipboard` through `IJSRuntime` (no script file). A browser that refuses (the API
  needs HTTPS) hides the button and shows a toast.
- **Actor names.** `AdminActorName` shows a name with the ID in a tooltip; a GUID is not the main value
  when a name is known. The names of a table page resolve in one call to `IAdminActorResolver` (a host can
  replace the default). A name shows to the signed-in admin only when:
  - it is an admin account name: every admin who can open the page sees it;
  - it is a user name (`UserType` is the key of the user type): the admin holds `users.<key>.read` of
    that user type. Otherwise the short ID shows, the same as for an unknown ID, so the result never says
    whether an ID exists.

  The default resolver caches only admin account names, 60 seconds, at most 1,000 entries, per instance.
  A rename, a deactivation or a deletion evicts the name after the commit on the instance that did it. **In a
  multi-instance host the other instances keep the old name for up to 60 seconds, unless `Cache.UseDistributedCache` is on (see [Caches](architecture.md#caches)).** User names are never
  cached: the user store has no batch call, so the resolver does one find for each distinct ID (at most
  100 for a page, four at a time).
- `AdminFormat` formats for the whole admin: `DateTime` (`yyyy-MM-dd HH:mm`), `Date`, and `Offset` for a
  tooltip (`UTC+02:00`) in the time zone of `AdminKitOptions.Dashboard.TimeZone` (UTC by default). **This
  zone applies to all admins and to every date that uses `AdminFormat`**; a per-admin zone does not exist
  yet. `AdminFormat.Number` and `AdminFormat.Bytes` are static and use `CultureInfo.CurrentCulture`, which
  the host sets with request localization. Inject `AdminFormat` in a page; do not format a date by hand.
- Existing pages (users, audit log, files, billing) move to the kit one by one; this release adds the
  parts and shows them on the sample UI kit page.

## Entity builder: select field and status chip

A host entity of `AddEntity` uses two kit components without a Razor page:

- `.Option(value, label)` or `.Options(source)` on a field makes it an `AdminSelect` in the
  form. The service checks on the server that a written value is one of the options. A column
  with the same key shows the option label and has an `AdminSelect` filter.
- `.Chip(value, tone, label)` and `.ChipDefault(tone)` on a column show the value as an
  `AdminStatusChip` in the list and on the detail page. The CSV export has the label as text.

```csharp
e.Column(p => p.Status).Filter()
    .Chip(OrderStatus.Paid, AdminStatusTone.Success, "Paid")
    .ChipDefault(AdminStatusTone.Neutral);
e.Field(p => p.Status).Option(OrderStatus.Open, "Open").Option(OrderStatus.Paid, "Paid");
```

The rules (the "none" option, an async source, the start checks, MCP) are in
[Host entities](entities.md#select-fields).

## Menu and layout

Every menu entry has an icon; an entry that gives none gets a default one. A group title is a plain
label (all groups stay open). The filter field at the top of the menu (Ctrl+K) matches entry and group
titles. Under 960 px the drawer is an overlay that starts closed and closes after a click on an entry;
under 600 px the sign-out link is in the drawer. The first link of each page is "Skip to content".
The 404 and access-denied pages have a "Go to the dashboard" button.
