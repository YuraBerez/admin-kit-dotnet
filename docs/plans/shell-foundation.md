## Implementation plan

**Approach.** Add the missing dialog and snackbar providers to `AdminLayout` and put three
public wrappers on top: a confirm service, a toast service and a state view. MudBlazor stays
internal: no public member has a MudBlazor type (ADR-0002, ADR-0010). Add `AdminButton` so a
page cannot choose a colour. Fix button text contrast in `AdminTheme`. One ADR records the
wrapper API (hard to reverse once shipped).

**Files.** Shell files that change (#47 builds on these; keep the diff small):
`Shell/AdminLayout.razor` — changed — add `MudDialogProvider`, `MudSnackbarProvider`; error content
becomes `AdminStateView` with retry. `Shell/AdminTheme.cs` — changed — contrast guard.
`wwwroot/adminkit.css` — changed — `:disabled` and button rules. `Resources/AdminKitStrings.resx`
— changed — new keys. `Hosting/` service registration — changed — add the two services.
New: `Components/AdminStateView.razor`, `Components/AdminButton.razor`, `Components/AdminConfirmDialog.cs`
(service), `Components/AdminToast.cs` (service), `Components/AdminConfirmDialogContent.razor`
(internal), `docs/ui-kit.md`, `docs/adr/0015-ui-kit-wrappers.md`. Shell buttons (sign out, profile) use the rules.

**Contracts.** All public, XML docs, lines in `PublicAPI.Unshipped.txt`. Scoped services.
- `sealed class AdminConfirmDialog { Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false, string? cancelText = null, CancellationToken ct = default); }`
- `sealed class AdminToast { void Success(string message); void Info(string message); void Warning(string message); void Error(string message, string? reference = null); }` (one toast per message text; errors stay until closed.)
- `AdminStateView` parameters: `AdminViewState State` (enum `Ready, Loading, Empty, Error`), `string? EmptyText`, `string? EmptyAction` + `string? EmptyHref`, `string? ErrorText`, `string? Reference`, `EventCallback OnRetry` (shows "Try again" when it has a delegate), `RenderFragment? ChildContent` (shown on Ready).
- `AdminPage` gets `string? BackHref`, `string? BackLabel` (additive; consumer: #47 and modules).
- `AdminButton`: `AdminButtonKind Kind` (`Primary` filled, `Secondary` outlined, `Danger` filled error, `Quiet` text), `string? Icon`, `string? Href`, `bool Disabled`, `EventCallback<MouseEventArgs> OnClick`, `ChildContent`.
- Error boundary: `AdminLayout` shows `AdminStateView` in `Error` with `OnRetry` = `_errorBoundary.Recover()`, plus the correlation ID from `IAdminContext` and a link to the dashboard. `AdminForbiddenException` path stays as is.
- Theme: private check in the `AdminTheme` constructor; if `Contrast(OnPrimary, Primary) < 4.5` choose near-black. Public `Contrast` already exists.

**Button rules (for `docs/ui-kit.md`).** One `Primary` per view; `Secondary` for other actions; `Danger` only inside a confirm dialog and for a delete row action; `Quiet` for cancel and low-risk links. A disabled button has a muted fill, dashed border and `cursor:not-allowed`.

**Tests.** bUnit: confirm returns true/false/cancel; destructive style; toast shows each kind and dedups; state view for each state and retry call; boundary retry recovers; `AdminButton` kind to class. Unit: theme contrast over default, dark and 20 host colours (label vs primary ≥ 4.5 in both modes). Browser style tests in `tests/AdminKit.IntegrationTests/SignIn/ShellFoundationStyleTests.cs` (next to `ShellPageStyleTests.cs`; no new test project) at 360 and 1280 px, light and dark: label contrast at rest and on hover (Danger fill included), disabled look, dialog, toasts, error view, no horizontal scroll. The unit test also covers hover and the Danger fill.

**Risks and open questions.** (1) Resolved: no new browser test project; Playwright tests stay in `tests/AdminKit.IntegrationTests`. (2) `AdminConfirmDialog` as a service, not a component: confirm. (3) `AdminButton` goes beyond the three AC lines; drop it if the owner wants less API. (4) Reference ID shown to the user must not reveal exception text.
