# 0017. Dashboard layout of one admin

- Status: ACCEPTED
- Date: 2026-12-13

## Context

The host decides which dashboard widgets show, in which order and how wide (ADR-0016). An admin
cannot hide a widget that they do not need, or put the widgets that they use first. The setting is
a personal view choice. It is not shared with other admins and it is not security data.

## Options

1. **Where the layout lives.**
   a. Browser storage: lost on another device, and not visible to the server.
   b. The `settings` table with one JSON value for each admin: no foreign key, and a delete of the admin leaves the value.
   c. A table with one row for each admin and widget, and a foreign key to `admins` with cascade delete.
2. **How an admin changes it.**
   a. Drag and drop: needs a script and has no keyboard path by default.
   b. Buttons: show or hide, move up, move down. No new script, and the keyboard works.
3. **Save.**
   a. Replace all rows of the admin.
   b. Replace only the rows of the widgets that the admin saw in edit mode.

## Decision

1c, 2b, 3b. The table is `admin.dashboard_layout` (`admin_dashboard_layout` on SQLite). The key is
`(admin_id, widget_id)`. A row has `hidden`, `position` (the rank in the list of the admin at the
time of the save, or null) and `updated_at`.

**Merge rule.** The host layer comes first and the admin layer never adds a widget:

1. The host options apply (`Enabled = false` removes a widget).
2. A widget without the permission of the admin is removed. A row for a widget that does not exist is ignored.
3. A widget with `hidden` is removed.
4. A widget with a `position` sorts by it and comes first. A widget without a row keeps the host order after them, so a new host widget shows last.

**Save.** One commit through `IAdminUnitOfWork`. The admin ID comes from `IAdminContext`, never from
the UI. A save replaces the rows of the widgets in the edit list and deletes the rows of widget IDs
that no widget has. It keeps the rows of a widget that the admin did not see in edit mode (a lost
permission, a host switch), so the choice of the admin comes back with the widget. A reset deletes
all rows of the admin.

**No audit entry.** A layout change is a personal view setting. It is not written to the audit log.

## Consequences

- No public API: the service is internal. A host cannot read or set the layout of an admin.
- A new table and one migration for each provider. Existing admins have no row and see the host layout.
- A role change that removes a permission hides the widget at once, and the stored row stays.
- No drag and drop. A later version can add it over the same rows.
