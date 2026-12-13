## Implementation plan
Builds on ADR-0016 (host options) and the shell UI kit (ADR-0015). Needs a short ADR-0017 (stored shape, merge rule).

**Approach.** Each admin may hide widgets and set their order. The host options stay the base layer. The admin layer only changes widgets that the host left enabled and the admin may see. It never adds a widget. One row per admin and widget is stored in `admin.dashboard_layout`.

**Data.** `AdminDashboardPreference`: `AdminId` (Guid, FK to `admins`, cascade delete), `WidgetId` (string, max 200), `Hidden` (bool), `Position` (int?, null = no own place), `UpdatedAt`. Key (`AdminId`, `WidgetId`). One migration `DashboardLayout` per provider (PostgreSQL, SQL Server, SQLite), same name, made with `scripts/add-migration.sh DashboardLayout`. Only a new table: existing admins have no row, so they see the host layout. The PostgreSQL 0.4.0 script test must still pass. Rows of a removed widget stay, are ignored, and a save of the layout deletes them.

**Merge rule** (`AdminDashboardLayout.Merge`, internal, pure). 1: `Arrange` gives the host list (host `Enabled=false` removed). 2: remove widgets without the admin permission and rows for unknown IDs. 3: remove widgets with `Hidden`. 4: widgets with a `Position` sort by it and come first; widgets without one keep the host order after them. A new host widget has no row, so it shows at the end of the list by default. The stored `Position` is the rank in the admin's full visible list at the time of the save.

**Unit of work and audit.** `AdminDashboardPreferences` (internal, scoped): `LoadAsync(adminId)`, `SaveAsync(adminId, IReadOnlyList<(WidgetId, Hidden)> ordered)`, `ResetAsync(adminId)`. Each write runs in one `IAdminUnitOfWork.ExecuteAsync`: replace all rows of the admin (delete + insert), one commit. The admin ID comes from `IAdminContext`, never from the UI, so an admin edits only their own layout. A layout change is a personal view setting and is not security data, so it is NOT written to the audit log (proposal, see question 1).

**Service API.** All internal. No public API and no `PublicAPI` change. A host has no need to read or write the layout.

**UI** (`Dashboard.razor` + internal `DashboardLayoutEditor.razor`, strings in all AdminKit locales). A "Customize" button opens edit mode. Each widget card gets a toolbar: show/hide toggle (hidden widgets show dimmed with the title only, so they can come back), Move up and Move down buttons (`aria-label` with the widget title, focus stays on the moved item, `aria-live` text "Moved to position N of M"). No drag in the first version (question 2). Buttons "Save", "Cancel" and "Reset to default" (confirm, then delete all rows). The edit list shows every widget the admin may see after the host layer. Empty state when all widgets are hidden: text with a link to restore.

**Tests.**
- Unit (`AdminKit.Tests`): merge rule (hide, order, new host widget at the end, removed widget, forbidden widget, host `Enabled=false` wins, reset); model snapshot has a migration for each provider.
- bUnit: edit mode toggle, up/down, keyboard (Enter/Space on buttons), reset, hidden widget not created.
- Integration (`AdminKit.IntegrationTests`, SQLite and PostgreSQL; `AdminKit.SqlServer.IntegrationTests`): save, load, reset, an admin cannot read or change another admin's rows, rollback on failure, delete admin removes rows.
- Browser style test next to `SignIn/ShellFoundationStyleTests.cs`: `/` in edit mode at 360 and 1280 px, no horizontal scroll, buttons visible, Tab reaches each control, move changes DOM order.
- Docs: `docs/dashboard.md` section, `CHANGELOG.md`, ADR-0017, `docs/entities.md` if it lists tables.

**Risks and open questions.**
1. Audit: no audit entry for a layout change (proposal). Confirm.
2. Drag and drop: skip in the first version, buttons only (keyboard-first, no new script). Confirm.
3. A role change that removes a permission hides the widget at once (the merge filters it), and the stored row stays. Accepted.
