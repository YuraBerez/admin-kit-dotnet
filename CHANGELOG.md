# Changelog

All notable changes are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

## [2.1.0] - 2026-12-30

Minor release: select fields and status-chip columns in the entity builder. Additive; no change for a host that does not use them.

### Added

- Entity builder: a select field. `.Option(value, label)` adds a static option and `.Options(source)` gets the options from an async source (`IServiceProvider`, `CancellationToken`; a new scope and the entity timeout each time). `.NoneOption(label)` sets the label of the "none" option of a field that can be empty. The form shows an `AdminSelect`; the list, the detail page and a column with the same key show the option label, and that column has an `AdminSelect` filter. The service checks on the server, for the form and for MCP, that a written value is one of the options: else `Invalid` with the code `not_an_option`. New public type `AdminEntityOption<TValue>` ([Host entities](docs/entities.md#select-fields)).
- Entity builder: a status-chip column. `.Chip(value, tone, label)` maps a value to an `AdminStatusTone` and a label, and `.ChipDefault(tone)` sets the tone of the other values. The list and the detail page show an `AdminStatusChip`; the CSV export has the label as plain text; a filter of the column is a select of every value of an enum or a Boolean (with the chip label where it is mapped) and of the mapped values for other kinds ([Host entities](docs/entities.md#status-chips)).
- `AdminKit.Mcp`: `describe_entity` shows the allowed values of a select field in `choices` and the options with their labels in the new `options`. `search_rows` and `get_row` return the stored value. `create_row` and `update_row` give the error code `not_an_option` for a value that is not an option, in the preview and in the commit.

## [2.0.1] - 2026-12-30

Patch release. No public API change.

### Fixed

- `AdminKit.Mcp`: a `tools/call` with a tool name that the server does not have is now audited. One aggregate entry for each token and minute (`adminkit_mcp.tool.unknown`, outcome failed, reason `unknown_tool`, `tool = unknown`, the count of calls) is written; the name of the client is never stored. The client still gets the same JSON-RPC error (`-32602`, "Unknown tool").

### Changed

- Package validation now compares each package with 2.0.0 (before: 1.2.0). The `CompatibilitySuppressions.xml` files of the 2.0 breaks and the `AdminKitFirstRelease` flag of `AdminKit.Mcp` are removed ([ADR-0025](docs/adr/0025-2.0-release-scope.md)).

## [2.0.0] - 2026-12-30

AdminKit 2.0 is a major release. It cleans up the public API with four breaking renames and removals
(each has a one-line migration, see the [upgrade guide](docs/upgrade-2.0.md)), and it adds the new
package `AdminKit.Mcp`, which lets an AI agent read and change admin data through the admin services.
Issuing a token needs a fresh proof (a current TOTP code, or the password for an admin without MFA), so a
stolen cookie session alone cannot make one; `TrustHandler()` is the explicit opt-in for an entity with a
handler. The provider packages ship three additive migrations (`McpTokens`, `AuditVia`, `AdminTokenStamp`); apply
them before the new version runs. The release publishes 14 packages. From 2.0.0 the compatibility policy
of 1.x applies to 2.x ([ADR-0025](docs/adr/0025-2.0-release-scope.md)).

### Breaking

AdminKit 2.0.0 collects these breaks ([admin-kit-dotnet#165](https://github.com/YuraBerez/admin-kit-dotnet/issues/165)).
1.x stays at 1.2.1, so there is no deprecation step.

- `UseNpgsql` is renamed to `UsePostgreSql` (package `AdminKit.PostgreSql`, same signature and behavior).
  Migration: replace `o.UseNpgsql(connectionString)` with `o.UsePostgreSql(connectionString)` in the
  `AddAdminKit` options. The EF Core `UseNpgsql` of `DbContextOptionsBuilder` is not changed.
- The module-pages `AdminKitBuilder.AddStoreBilling(...)` is renamed to `AddBilling(...)` (package
  `AdminKit.StoreBilling`), the same pattern as `AddFiles`, `AddQuiz`, `AddFeatureFlags` and `AddChallenges`
  (module name, not package name), and it no longer shares a name with the StoreBilling call. Migration:
  replace `.AddStoreBilling(b => ...)` on the AdminKit builder with `.AddBilling(b => ...)`. Keep
  `services.AddStoreBilling()` of the StoreBilling package. The start-check messages now begin with `AddBilling:`.
- `QuizAnswersRequest` moves from the namespace `Microsoft.AspNetCore.Builder` to `AdminKit.Quiz`.
  Migration: add `using AdminKit.Quiz;` where you name the type.
- `AddAdminFiles` is removed. Migration: use `AddFiles` (same signature and behavior).
### Added

- `AdminTextField`: new `AdminTextInputKind.OneTimeCode` (numeric keyboard, `autocomplete="one-time-code"`)
  and `FocusAsync()`.
- New package `AdminKit.Mcp` (ADR-0024): `AddMcp(o => ...)` adds the module `adminkit_mcp`
  with the permissions `adminkit_mcp.use` and `adminkit_mcp.tokens.manage` (sensitive), both granted
  to no built-in role, and `MapAdminKit` maps the stateless Streamable HTTP endpoint
  `{prefix}/adminkit_mcp` (`POST` only) in the admin branch with its own bearer scheme `AdminKit.Mcp`.
  `AdminMcpOptions` has the entity opt-ins (`Entity(key, e => e.AllowCreate().AllowUpdate()
  .AllowActions(ids).RevealSensitive())`, `ExcludeEntity`), `FeatureFlags.AllowWrites`,
  `MaxTokenLifetime`, `TokenIdleTimeout`, `RowBudgetPerHour` and `RateLimits`; the start fails for an
  opt-in that the entity does not support. The endpoint is isolated from a host MCP server in the same
  process, which must be stateless. Dependency:
  `ModelContextProtocol.AspNetCore` `[2.4.1, 3.0.0)` (ADR-0008 amendment). Guide:
  [docs/mcp.md](docs/mcp.md).
- Agent Skills for `AdminKit.Mcp` in `skills/`: `adminkit-mcp` (for agents that use the server) and
  `adminkit-mcp-host` (for developers who wire it into a host). Linked from the README and
  [docs/mcp.md](docs/mcp.md#agent-skills).
- `AdminKit.Mcp` entity write tools `create_row`, `update_row` and `run_row_action` (ADR-0024, amendment
  "entity write tools"): writes only through the entity service of the form and the action runner;
  `confirm = false` is a preview that runs the checks and saves nothing (a handler is never called);
  only MCP-writable fields (no host setter, a mapped scalar path, not sensitive also with
  `RevealSensitive()`, not the soft-delete member, not read by a query filter or the base scope, a
  foreign key only to the primary key of one registered entity of the same context, checked against
  the scope of its target); results with statuses and codes only; the built-in delete and restore take
  1 ID. New start errors for a delete with a cascading dependent, a crossing title on delete or restore,
  a required field that MCP cannot write, a filter that the check cannot read, and a handler entity.
  New `AdminMcpEntityOptions.TrustHandler()`. Internal in the core: `IAdminEntityService.PreviewCreateAsync`,
  `PreviewUpdateAsync`, `InScopeAsync(entity, id, deleted)` and fixed codes of the field errors.
  Guide: [docs/mcp.md](docs/mcp.md#entity-write-tools).
- `AdminKit.Mcp` feature flag tools `list_feature_flags`, `set_feature_flag` and `reset_feature_flag` (ADR-0024,
  amendment "tool sources and flag tools"): a page of the flags in key order; a preview with `confirm = false`
  that writes nothing; the version rule with 0 for a key that has no override; results with codes only; the
  write tools need `FeatureFlags.AllowWrites`, `flags.manage` in the MFA window and the write limit. A package
  can offer tools through the new internal contract `IAdminMcpToolSource`, with no reference to the SDK
  (`AdminKit.FeatureFlags` has none). New tool error property `argument` on `invalid_argument`. Guide:
  [docs/mcp.md](docs/mcp.md#feature-flag-tools).
- `AdminKit.Mcp` request pipeline (ADR-0024, amendment "request pipeline"): per-token call limit
  (`429` with `Retry-After` and a JSON-RPC body before the handler) and write limit (tool error
  `rate_limited`), both sliding windows; a row budget for each token and entity over the rows that the
  read tools return (`row_budget_exceeded` with `retry_at` and `rows_left`; none with
  `entities.<key>.export` in an MFA window); the result envelope `{ data, notice }` and tool errors
  with fixed texts (`missing_permission`, `mfa_required`, `read_only_token`, `token_not_valid`,
  `rate_limited`, `row_budget_exceeded`, `service_error`, `invalid_argument`, `tool_unavailable`); write tools hidden from a read-only token
  and by the list rule of each tool, at list time and at call time;
  a database re-check of the token before a write or a reveal; audit entries at once for writes,
  reveals, audit-log reads and refused calls, and per-minute aggregates for other reads
  (`adminkit_mcp.tool.read`) and limit refusals (`adminkit_mcp.tool.denied`), written about 5 seconds
  after each minute and on host stop. Tools read rows only through the pipeline helpers; an
  architecture test checks the IL of the tool types. Guide: [docs/mcp.md](docs/mcp.md).
- `AdminKit.Mcp` entity read tools (ADR-0024, amendment "entity read tools"): `whoami`, `list_entities`,
  `describe_entity`, `search_rows` (page of at most 50 rows, filters, sort, search, deleted rows) and
  `get_row` (detail values, title, child tables of at most 20 rows, the `v1.` version text, and the
  opt-in reveal of sensitive values). Each tool has a fixed input schema and a strict argument reader
  (`invalid_argument` with `error.argument`, the key path). New error codes `entity_not_found` (also
  for an excluded entity), `row_not_found` and `reveal_not_allowed`. Members that read another
  entity's sensitive member, an excluded entity or host code are masked over MCP, and child rows count
  against the row budget. Internal: `AdminEntityQuery.KeyOrder` in the core. Guide:
  [docs/mcp.md](docs/mcp.md#tools).
- `AdminKit.Mcp` audit-log tools (ADR-0024, amendment "audit tools"): `search_audit` (filters, a 7 day
  default window and a 31 day cap, older-only paging with an opaque cursor, no `before`/`after`, no IP) and
  `get_audit_entry` (stored `before` and `after` as JSON; top-level keys named like an IP address are left
  out). Both need `audit.read` and a token inside its MFA window, and write one call entry with the entry IDs.
- `AdminKit.Mcp` tokens (ADR-0024): an admin with `adminkit_mcp.use` issues a personal bearer token
  (`akmcp_` and 32 random bytes; only the SHA-256 hash and a 12-character prefix are stored; 1, 7 or 30
  days up to `MaxTokenLifetime`; read only by default; at most 10 usable tokens; MFA-grade until
  `Session.AbsoluteTimeout` after an issue in an MFA session). The endpoint now authenticates these
  tokens and checks `adminkit_mcp.use` on every call (`403` without it). A token stops when it expires,
  is revoked, is idle for `TokenIdleTimeout`, when the admin is deactivated, or when the token stamp of
  the admin changes (password change or reset, "sign out everywhere", role change, deactivate and
  reactivate, 2FA reset or enrollment, new recovery codes); a normal sign-out does not stop it. Each
  client address can fail 10 authentications a minute (`429` with `Retry-After`). Audit actions
  `adminkit_mcp.token.create`, `.revoke` and `.rejected`. Rows that ended more than 30 days ago are
  deleted daily. Guide: [docs/mcp.md](docs/mcp.md#tokens).
- `AdminKit.Mcp` token UI (ADR-0024): a section "MCP tokens" on `/profile/sessions` (list with name, prefix,
  read only, MFA-grade until, created, expires, last used and last IP; a create dialog with a name, a
  lifetime of 1, 7 (default) or 30 days up to `MaxTokenLifetime` and "read only" on by default, which says
  whether the token is MFA-grade and until when, links to the step-up page when it is not, and shows what
  stops a token; the token text shows once, with a copy button; revoke after a confirm) and a section on
  `/admins/{id}/sessions` for an admin with `adminkit_mcp.tokens.manage` (list and revoke). The package
  adds them through the sessions-section seam of the core. The strings are in the module resources
  (English). The light success toast now has dark text (white on the success green is 3.3:1).
- Admins have a nullable column `token_stamp` (migration `AdminTokenStamp` on PostgreSQL, SQL Server and
  SQLite; add-only, no backfill). Apply the migration before the new version runs, as for every
  AdminKit migration. A plain sign-out now renews only the security stamp; every other action that
  renewed the security stamp also renews the token stamp.
- Audit entries have a nullable column `via` (text, at most 20 characters) that names the channel
  that caused the entry. It is null for the admin UI (and for every existing row) and `mcp` for an
  entry that an MCP call causes. `AdminContext` reads it from the claim `adminkit:via` of the
  `AdminKit` identity, and the audit writer stores it; `IAdminContext` does not change. The audit page
  shows a "via MCP" badge on the row and in the detail, and has a `via` filter (`?via=mcp`). Each
  provider package has one migration, `AuditVia`, that adds the nullable column (additive, ADR-0020; no
  data change and the append-only guard triggers are untouched).
- The provider packages ship a new migration `McpTokens`. It only adds the table `admin.mcp_tokens`
  (`admin_mcp_tokens` on SQLite) for the bearer tokens of a later MCP package (ADR-0024). No code
  reads or writes it yet. A host that grants the rights of the runtime role by hand grants
  `SELECT`, `INSERT`, `UPDATE` and `DELETE` on the new table; `migrate --grant-to` does it.
- Internal seams for the later `AdminKit.Mcp` package (ADR-0024), with no effect on a host that
  does not add that package: a branch endpoint with its own bearer scheme inside the admin branch,
  a section slot on the sessions pages, a read of an entity row that masks every sensitive member,
  and the module ID `adminkit_mcp` for that package (inside the reserved prefix; the list of
  reserved IDs does not grow). No public API changes.

### Security

- Issuing an MCP token now needs a current TOTP code (or the password for an admin without MFA) in the
  create dialog. Failures count toward the sign-in lockout, a TOTP code works once, and a read-write
  token needs an MFA session. A stolen cookie session alone can no longer make a token. New refusal
  codes: `proof_required`, `proof_failed`, `proof_replay`, `proof_unavailable`, `locked_out`,
  `mfa_required`; a refused issue writes a failed `adminkit_mcp.token.create` audit entry.

### Changed

- `AdminKit.Mcp` final security review (ADR-0024, amendment "final security review and shipped numbers"):
  a token is MFA-grade only until the end of the MFA session that issued it (its sign-in time plus
  `Session.AbsoluteTimeout`), not for a full `Session.AbsoluteTimeout` after the issue; a cookie without a
  sign-in time issues a token that is not MFA-grade. The flag write tools now have `destructiveHint: true`,
  as the entity write tools. [docs/mcp.md](docs/mcp.md) is complete for 2.0.0: quick start, opt-ins
  (`AllowCreate`, `AllowUpdate`, `AllowActions`, `RevealSensitive`, `TrustHandler`, `ExcludeEntity`,
  `FeatureFlags.AllowWrites`), read-only tokens, the MFA window, client configuration with the skills,
  the prompt-injection posture (`confirm` is not a human approval), known limits, and the corrected
  top-level `status` of `run_row_action`. Links from the docs index, the architecture (threat T20),
  the module guide and getting started. The demo host enables the server: the read tools for every
  entity and `update_row` for "Products", whose version is now the PostgreSQL `xmin` column, so a stale
  version is a conflict.
- With such a branch endpoint (only then): a host without an authentication scheme of its own gets
  `DefaultChallengeScheme = AdminKit` and no default authenticate scheme, so the admin login stays
  its challenge and the admin cookie is never authenticated before the admin branch. The start
  fails when the host sets `DefaultScheme` or `DefaultAuthenticateScheme` to `AdminKit`, or when an
  admin route can match a path below the endpoint (for example a host static file under
  `wwwroot/adminkit_mcp/`). A host `IClaimsTransformation` that returns a new principal is refused
  on the endpoint (`401`, fail closed); the admin pages do not change. A default policy scheme that
  forwards to `AdminKit` is not detected; do not use one.

### Tests

- New project `tests/AdminKit.Mcp.IntegrationTests`: the threat-model suite of ADR-0024 ("Verification"),
  one test for each abuse case, over HTTP on Kestrel with real tokens and tools on PostgreSQL (the
  `byte[]` row version of `update_row` on SQL Server). CI runs it on both MCP SDK legs (the lowest
  and the newest 2.x), and `scripts/check.sh` runs it.
### Fixed

- `AdminKit.Mcp` entity write tools ([#197](https://github.com/YuraBerez/admin-kit-dotnet/pull/197)): the start
  check of the delete opt-in also fails for an optional foreign key with `ClientSetNull` (the EF default),
  `Restrict` or `NoAction`. EF sets the foreign key of a tracked dependent (an `Include` in the base scope, an
  `AutoInclude()` navigation) to null on the delete. Set `OnDelete(DeleteBehavior.ClientNoAction)` on an
  optional foreign key, or make it required, to get `in_use`. A hard delete of a row with a tracked required
  dependent without a cascade now gives `in_use`, not a service error (the UI too). `TrustHandler()` now waives
  the fallback for a filter that MCP cannot read: before, every field stayed refused. The members that the
  filter reads in a part that MCP can read stay refused.
- `AdminKit.Mcp` entity write tools: with `TrustHandler()`, a member of the row that a filter or the base scope
  gives to a delegate or a host method (`h => Check(h.TenantId)`) stays refused; before, MCP could write it. A
  filter that gives the whole row to host code or a delegate (`h => Check(h)`) now refuses every field also with
  `TrustHandler()` (before, the trust waived it), and the start check says why. Give the host code the members
  that it needs. The check at the time of each write call follows the same rule: `create_row` and
  `update_row` refuse the field as `invalid_argument`, not a `service_error`.

## [1.2.1] - 2026-12-29

This patch release fixes two bugs. Editing a row of an entity with a SQL Server `rowversion` token no longer
gives a false conflict, and `AdminTextField` no longer blocks typing when `MaxLength` is not set. It adds no
public API.

### Fixed

- Editing a row of an entity whose concurrency token is a `byte[]` (for example a SQL Server `rowversion`)
  always gave a conflict. The write path now compares the token with the EF value comparer of the
  property, not with reference equality.
- `AdminTextField` with the default `MaxLength` (0, no limit) rendered `maxlength="0"`, so a browser
  accepted no typed character. The field now has no limit of its own in that case. A `MaxLength`
  above 0 is unchanged. The other kit components do not forward a numeric default as a limit.

## [1.2.0] - 2026-12-29

This release gives the admin UI a visual refresh and adds two optional capabilities. The refresh: one
design token layer, a new shell and sign-in look with a light, dark and automatic theme switch, one
table look (density and a sticky header), and new kit components (`AdminTextField`, `AdminSelect`,
`AdminAlert`, `AdminMultiSelect`, `AdminNumericField`) that the Identity, Feature flags, Files and
Store billing pages now use. New: the optional package `AdminKit.Challenges` (programs of days with
a draft and publish lifecycle), stored admin sessions with a forced sign-out, row links on entity
registrations, and an opt-in distributed cache for the dashboard widgets. The 1.x security review,
the public API audit and the measured large-data guide are included. The provider packages ship the
`AdminSessions` and `ChallengeTables` migrations (they only add tables). The look of the pages
changed, so host CSS overrides of `adminkit-*` classes may need a check.

### Added

- `e.AddRowLink(label, urlTemplate, icon, permission)` on an entity registration adds a link to a page
  of the host on each row of the list and on the detail page. The template is a relative URL with
  `{id}` (the row ID is URL-encoded); it is checked at registration. The link hides when the admin
  lacks the permission.
- An opt-in distributed cache for the dashboard widget results (`AdminWidgetCache`) and the names of
  admin accounts: `AdminKitOptions.Cache` (`AdminCacheOptions`) with `UseDistributedCache` (default
  `false`) and `KeyPrefix` (required when on, so two hosts that share one Redis do not collide). It
  uses the host's `IDistributedCache`, stores JSON, and an eviction after a rename reaches every
  instance. A failing distributed cache is a miss, never a failed page. The permission cache and the
  session cache stay in memory (10 seconds) by design. The default does not change. The built-in
  "latest users" widget stays in memory (it has email and display name, and `object` field values that
  do not round-trip through JSON). A host result type that does not round-trip is logged once and then
  kept in memory. A distributed read has a 250 ms limit and counts as a miss after it.
- `IAdminUserStatsStore.CountCreatedRangesAsync` and `CountActiveRangesAsync` (default interface
  members, so an existing store keeps working) with the new `AdminTimeRange` type. The Identity
  store counts all ranges in one conditional aggregate query.
- `docs/performance-1x.md`: measured numbers on 100 000 and 1 000 000 users, the recommended host
  indexes and the settings for large data. The opt-in harness is `tests/AdminKit.PerformanceTests`
  (skipped unless `ADMINKIT_PERF=1` is set, so CI and release do not run it).
- A theme switch (automatic, light, dark) in the app bar and under the sign-in card. Automatic stays
  the default and follows the system setting; the choice is kept in the browser of the admin.
  `AdminKitOptions.ShowThemeSwitch` (default `true`) hides it. The colour tokens now also apply under
  `:root[data-theme="dark"]`, and `:root[data-theme="light"]` turns the dark media query off.
  `--adminkit-content-width` (80rem) is a new token.
- `AdminKit.Challenges`: the day editor has one tab per locale (`AddChallenges(o => o.Locales.Add("uk"))`). The default locale is the source of truth: a text that is empty in a configured locale shows its fallback on the tab and is published as the default text.
- `AddFiles` adds the Files module. It replaces `AddAdminFiles`.
- `AdminDataTable.Density` (`AdminDataTableDensity.Comfortable` or `Compact`, default `Comfortable`) for
  denser rows, and `AdminDataTable.StickyHeader` (default `false`) to keep the header row at the top of a
  scrolling box. Both are additive.
  The sticky box is keyboard-focusable. In card mode (under 480 px) it has no height limit and the header does not stick.
- Kit form wrappers `AdminTextField`, `AdminSelect<T>` (choices as `AdminSelectOption<T>` data) and
  `AdminAlert` (four tones, optional close button), so a module needs no raw `MudTextField`,
  `MudSelect` or `MudAlert`. They are outlined and dense, take `@bind-Value` and the validation of an
  `EditForm`, and pass through only `aria-*`, `data-*` and `autocomplete` attributes. The sample UI kit
  page shows them.
- `AdminMultiSelect<T>` (`SelectedValues` / `SelectedValuesChanged`, over the same `AdminSelectOption<T>`;
  it shows the `EditForm` message of the collection) and `AdminNumericField<T>` (`Min`, `Max`, `Step`,
  `HideSpinButtons`, `EndText` such as "%"; works with `@bind-Value:after`). `AdminTextField` gets
  `EndText`, `AutoGrow` with `Lines` and `MaxLines`. `AdminAlert` gets `Role`: by default only an
  error has `role="alert"`; info, success and warning have `role="status"`.
- A visual baseline of the sample UI kit page: a browser test takes screenshots of it in light and dark
  at 360 and 1280 px (into `artifacts/uikit/`) and runs an axe accessibility scan. The violations that
  exist today are recorded in `tests/AdminKit.IntegrationTests/Baselines/uikit-axe.txt`; a new violation
  or a stale line fails the test. The sample page also shows all four chip tones, stat tiles and a trend chart.
- `AdminKit.Sqlite`: `ModelConfigurationBuilder.UseAdminKitSqliteDateTimes()` maps the `DateTimeOffset` columns of the host's own context for SQLite, so a host adds no converter itself. The upgrade of a database that has text dates is in [docs/identity.md](docs/identity.md).
- Catalog form: Paddle rows get the same courtesy checks as Stripe. An add needs a price ID (`pri_...`)
  as the product ID and no offer ID.
- `AdminDataTable.Paged` (default `true`): `false` shows every row that the load callback gives, with
  no pager. `AdminFormActions.CancelDisabled` (default `false`) disables Cancel, for example while
  the form is busy.
- `AdminKit.Challenges`, a new optional package (ADR-0023): a challenges builder with programs of days (lesson, micro action, cheer, optional art key) whose texts are kept for each locale, a draft and publish lifecycle with immutable snapshots, a program list and a basic editor, a published read model (`ChallengeDelivery`) for the host, and one `ChallengeTables` migration in each provider.
- Admin sessions: every sign-in is stored (`admin_sessions`, one `AdminSessions` migration in each provider), `/profile/sessions` and `/admins/{id}/sessions` list the active sessions and end one or all of them, and an ended session is rejected at its next request. Existing cookies end once, because they carry no session ID.

### Changed

- The package references of MudBlazor, EF Core, the EF Core providers and `Azure.Storage.Blobs` are
  now ranges bounded by the next major version (for example MudBlazor `[9.17.0, 10.0.0)`). The upper
  bound protects a host from a silent incompatibility: a host that already runs the next major version
  of one of these packages gets a restore error against AdminKit 1.x, not an incompatible build. A host
  on a newer minor version needs no change. The lowest versions are the same as before. The supported
  range of each dependency is in [docs/architecture.md](docs/architecture.md).
- The dashboard widgets "new users" and "recently active" read the user table once instead of
  nine and three times (3.6 and 2.2 times faster at one million users).
- Shell and sign-in look: the selected menu entry has a bar and bold text, the page header has a
  bottom line, the content is at most 80rem wide (before: the 1920 px container), and the sign-in card
  is flat. One focus ring for every control (the 2 px brand-colour ring with a 2 px offset) and one
  shadow rule (surfaces are flat; menus, popovers, the picker list and dialogs have the large shadow).
  A host CSS rule that targets `.adminkit-content` or sets a per-control focus outline can need a
  change (markup and CSS are not public API, ADR-0020).
- Core components on the design tokens (ADR-0022): `AdminButton` is as tall as a text input (2.75 rem)
  and a disabled button has a quiet fill and a plain border (no dashed border, no `!important`).
  `AdminStatusChip` is a soft tinted chip with the normal text colour, which fixes the low contrast
  of the success tone. `AdminFormSection`, `AdminFormActions` and the `AdminConfirmDialog` use the
  space, radius, shadow and font scales. `AdminStateView` shows a skeleton while it loads, and the
  empty state has an icon and a primary next-step button. New optional parameters:
  `AdminStateView.EmptyIcon` and `AdminStateView.EmptyActionContent` (a slot for a next-step button).
  Host CSS that overrides the old look of these components may need an update.
- One table look: the data table and the simple tables of the pages (detail pages, billing lists, the
  entity list) share one set of table tokens (`--adminkit-table-pad-block`, `--adminkit-table-pad-inline`,
  `--adminkit-table-radius`, `--adminkit-table-sticky-height`). The header is on the surface in the text
  colour (it was grey, small text on the page background), rows have a hover state, and long text wraps
  instead of widening the table. The card layout under 480 px is unchanged, except that a sticky data table
  there has no height limit (see `StickyHeader`). A host CSS that overrides
  the old simple-table header or padding can shift; the markup and class names stay.
- The Roles, Admins, Entities, Profile, MFA enrollment and sign-in pages use the UI kit instead of
  their own markup. The roles list and the admins and invitations lists are `AdminDataTable`s (a
  pager and an empty text). The delete of a role, the revoke of an invitation and the actions of an
  admin ask in the `AdminConfirmDialog` (the confirm button of a destructive action has the danger
  look). The forms are `AdminFormSection`s with `AdminFormActions` (a busy spinner, and a reason
  under a disabled Save). The entity list shows its load, empty and error states with
  `AdminStateView`, and the header buttons are `AdminButton`s. The Profile, MFA and recovery-code
  pages group their forms in `AdminFormSection`s. The public API, the routes and the behavior do not
  change. The stable CSS hooks of the replaced buttons and tables (for example
  `adminkit-role-save`) are replaced by the kit classes and `data-action` attributes.
  The roles, admins and invitations lists still show every row (no pager). Like every
  `AdminDataTable`, they start their load after the first render, so the server-rendered HTML holds
  the page and the loading state and the rows appear on the first circuit render. Cancel stays
  disabled while a save or a delete runs.
- `AdminKit.StoreBilling` requires `StoreBilling.Entitlements` 1.2.0 or later (the range is `[1.2.0, 2.0.0)`).
  A host on StoreBilling 1.1 must upgrade StoreBilling to 1.2.0 first.
- One design token layer (ADR-0022): the `--adminkit-*` colour, radius, font size, shadow and focus ring tokens are generated from `AdminTheme` for the shell and the sign-in pages, light and dark; the stylesheet has no colour literals. Radii and font sizes move to a scale (a few differ by 1 to 2 px), and host CSS that overrides `--adminkit-*` values may need a more specific selector.
- The Feature flags, Files and Store billing pages use the UI kit: lists are `AdminDataTable`s, the
  file delete asks in the `AdminConfirmDialog`, forms use `AdminFormSection` and `AdminFormActions`
  (the destructive confirm has the danger look), and the pages use no MudBlazor spacing classes or
  plain `MudButton`. The public API does not change. The Files list pages with Next and Previous
  instead of "Load more".

### Deprecated

- `AddAdminFiles` is `[Obsolete]`. Use `AddFiles` (same signature, same behavior), the name that
  `AddFeatureFlags`, `AddQuiz` and `AddStoreBilling` follow. `AddAdminFiles` works in 1.x and 2.0 removes it.
  The public API audit of 1.x is in [docs/api-audit-1x.md](docs/api-audit-1x.md).

### Fixed

- Accessibility: the dashboard widget titles are level-two headings (the heading levels no longer skip
  a level), and the "Add day" button of the challenge editor has an accessible name that contains its
  visible text. A new browser test runs axe on every admin page that the test host serves (sign-in,
  shell, identity, users, entities, profile, and the Files, FeatureFlags, StoreBilling, Quiz and
  Challenges modules) in light and dark at 1280 and 360 px; no violation remains.

### Security

- The CSV export keeps at most 5 live tickets for each admin (a new ticket removes the oldest ticket
  of the same admin), so one admin can no longer push out the tickets of other admins. The limit of
  1,000 for the process stays as a backstop.
- A PDF is now stored and served by the local store as `Content-Disposition: attachment`, like the
  other risky types. `docs/files.md` lists the `nosniff` and sandbox CSP headers that a host sets at
  the CDN for the S3 and Azure Blob stores.
- Behavior change: a PDF link, `<iframe>` or `<embed>` that showed the PDF in the browser now
  downloads it. On the local store this applies to existing PDFs at once. S3 and Azure Blob objects
  keep the old inline disposition until they are uploaded again or their metadata is rewritten; see
  [docs/files.md](docs/files.md).
- The 1.x security review ([docs/security-review-1x.md](docs/security-review-1x.md)): file uploads,
  the CSV export ticket, the masking of sensitive entity members and the CSP against OWASP ASVS 5.0.
- `AdminKit.StoreBilling`: a revoke finds the grant with `FindManualGrantAsync(subject, id)` and
  calls the subject-scoped `RevokeGrantAsync(subject, id, ...)`. Before, the owner check read at
  most 1,000 grants of the user, so a user with more manual grants got a false "not found", and the
  revoke itself took only the grant ID.
- `AdminKit.StoreBilling`: a new start check (B7) reads one empty page of the StoreBilling tables
  (manual grants, store grants and, with the statistics queries, the event history) after the host
  has started. When a read fails (a forgotten migration), it LOGS an error that names the missing
  table and the fix (`AddStoreBilling: the StoreBilling tables cannot be read`), not later only as
  a failed subscriptions tab and failed widgets. It never stops the host, so every host that
  starts on 1.1.0 still starts. A migration in `IHostedService.StartAsync` runs before the check;
  a migration in `BackgroundService.ExecuteAsync` may finish after it, and then the logged error
  is not a problem.
- CSV export: a text cell that starts with a null character or the full-width `=`, `+`, `-` or `@`
  (U+FF1D, U+FF0B, U+FF0D, U+FF20), also after a `,` or `;`, now gets a leading `'` too.
- **Breaking** for a misconfigured host: a `Reference<T>` whose `display` or `search` text reads a
  sensitive member of a registered target entity now stops the start (E9). Its text shows on the
  list and in the export, and the picker searches it. Fix: remove the sensitive member from the
  `display` or `search` expression, or show another member of the target.

### Docs

- A new getting-started guide for 1.x (new host on SQLite or PostgreSQL), the upgrade guide [docs/upgrade-to-1.0.md](docs/upgrade-to-1.0.md) from 0.x, and a demo host: the sample host now seeds more data and a demo SuperAdmin in Development ([docs/demo.md](docs/demo.md)).

### Tests

- The packed-host tests now also pack `AdminKit.StoreBilling`, `AdminKit.Quiz`, `AdminKit.Identity` and
  `AdminKit.Challenges`. A host that uses the packed packages loads the billing catalog and dead-letter page,
  the Identity users list, and the quiz and challenges lists and editors, and checks their style at 360 and
  1280 px.

## [1.1.0] - 2026-12-23

This release adds `AdminKit.Quiz`, a new optional package: an admin builds and publishes a quiz
(an onboarding questionnaire), the host serves the published version to its clients and receives
their answers. Guide: [docs/quiz.md](docs/quiz.md). The other packages ship with the quiz tables
(internal entities in the core, one `QuizTables` migration in each provider) and no public API change.

### Added

- `AdminKit.Quiz`, a new optional package (ADR-0021, #137, epic #136): the domain model and the storage of
  quizzes. A quiz has ordered steps of four types (info, single choice, multiple choice, slider), a stable
  field key for each question, and an optional background image URL for each step. A draft is editable; a
  publish makes an immutable, versioned snapshot (a JSON document) and an unpublish stops serving it. An
  answer session stores the answers of an anonymous client (a client GUID) as JSON that is checked against
  the snapshot. New tables `quizzes`, `quiz_steps`, `quiz_snapshots` and `quiz_sessions` in the AdminKit
  schema, with one migration `QuizTables` in each provider package (schema changes only add, ADR-0020).
  The public API is `AddQuiz()` (module ID `adminkit_quiz`, permissions `adminkit_quiz.view` and
  `adminkit_quiz.manage`).
- `AdminKit.Quiz` delivery side (#139, epic #136): `QuizDelivery` gives the published quiz as the JSON snapshot document
  (ordered steps, types, background image URLs, field keys, version) and takes the answers of an anonymous client
  (client GUID and the published version). The answers are checked against the snapshot; a send again replaces the
  answers and moves the session to the sent version. A result tells nothing published, version conflict or invalid
  answers. The host registers `IQuizAnswersHandler` to receive each stored, typed answer set, and calls
  `DeleteSessionsOlderThanAsync` or `DeleteSessionAsync` for the retention. `MapQuizEndpoints` (opt-in, no
  authorization assumed) maps `GET {prefix}/{quizKey}` and `POST {prefix}/{quizKey}/answers`. Guide: `docs/quiz.md`.
- `AdminKit.Quiz` admin UI (#138, epic #136): the page `/adminkit_quiz` lists the quizzes (search, create a draft,
  delete a quiz that was never published; the delete button is disabled with the reason for any other quiz) and
  the page `/adminkit_quiz/{id}` edits one. The editor has the title, the ordered steps (add, edit, delete, move up
  and down) with an editor for each type (info text, choice options with stable keys, slider min, max, step and
  labels), the field key, and the background image URL. Editing changes the draft only; "Save draft" stores it,
  "Publish" (with a confirm) makes the next snapshot, and "Unpublish" stops serving the live one. A change that
  another admin made first, or that breaks a rule, shows as text on the page. Every change is audited
  (`adminkit_quiz.create`, `.save`, `.publish`, `.unpublish`, `.delete`). The pages need `adminkit_quiz.view`;
  the controls need `adminkit_quiz.manage`. The menu entry "Quizzes" is in the module group. The background
  image is a URL field; a file picker for `AdminKit.Files` is not part of this release. The project is now a
  Razor project (ADR-0010).

## [1.0.0] - 2026-12-22

This is the first stable release of AdminKit. From 1.0.0 the 1.x compatibility policy applies
([ADR-0020](docs/adr/0020-1x-compatibility-policy.md)): a minor or patch version only adds, and a breaking
change needs a new major version. The policy covers the public API, the database schema, dependency ranges,
deprecation and the reserved module IDs. All packages keep the same version. The two breaking items below are
the last ones that 0.x rules allow; the reserved IDs are now fixed. The release also adds the entity picker
and link, and moves the users and audit log pages to the data kit.

### Breaking

- Reserved prefix `adminkit` (ADR-0020). A host module ID or menu group ID that is exactly `adminkit` or
  starts with `adminkit_` now stops the start. These IDs worked in 0.6.0; no other ID changes. Rename the
  module (and its permissions, menu groups and routes, which start with the module ID). Permissions and
  widget IDs follow the module ID, so they are covered. The reserved list (`roles`, `admins`, `settings`,
  `audit`, `users`, `entities`, `system`, `admin`, `auth`, `setup`, `login`, `logout`, `invite`, `profile`,
  `dashboard`) and the module IDs of the optional packages (`files` for AdminKit.Files, `flags` for
  AdminKit.FeatureFlags, `billing` for AdminKit.StoreBilling) are fixed in 1.0.0; built-in IDs such as
  `system` keep working, and a package module keeps its own ID (the check reads the assembly of the module
  type). A host module `files`, `flags` or `billing` now stops the start with a message that names the package. The start error now says
  which ID is reserved, why and how to rename it.
- `IAdminWidgetAvailability` is async (0.x, ADR-0020 applies from 1.0). `bool IsAvailable(IServiceProvider)`
  becomes `ValueTask<bool> IsAvailableAsync(IServiceProvider, CancellationToken)`. **Migration (one line):**
  `public bool IsAvailable(IServiceProvider s) => X;` becomes
  `public ValueTask<bool> IsAvailableAsync(IServiceProvider s, CancellationToken ct) => ValueTask.FromResult(X);`.
  The registration does not change. Each check has a time limit of 2 seconds: past it the widget is hidden
  and the dashboard logs it. A check must honor its token. Details: [docs/dashboard.md](docs/dashboard.md).

### Added

- Entity picker and link (ADR-0019, `docs/ui-kit.md`): `AdminEntityPicker` (a search select over one callback
  that takes `AdminPickerRequest` and returns `AdminPickerPage` of `AdminPickerItem`; pages of 10, a "Show more"
  option, a debounce of 300 ms, the last request wins; the WAI-ARIA combobox pattern with a live region) and
  `AdminEntityLink` (a link to the row of a registered entity for an admin who holds `entities.<key>.read`, the
  short ID for any other admin). The entity form uses the picker for a foreign key, a calendar and a time input for
  a date and a time, the short ID with a copy button for a key that the form cannot change, and asks
  "Leave without saving?" before a link click leaves a changed form (the browser asks before a tab close).
  A date and time in the form, the list and the detail page uses `Dashboard.TimeZone`; filters and the CSV
  export stay UTC. A reference whose target row is not found shows "(deleted) <short key>". Each place says which
  zone it uses: a date column header and a detail label show the zone ID, a cell shows the offset of its own date
  in a tooltip, and a filter label and the export note say UTC. The form label shows the offset of the edited date
  (correct across a clock change). The list scrolls the active picker option into view on arrow keys.
- Users and audit log pages on the data kit (ADR-0018, UX audit findings of both pages). **User list:**
  `AdminDataTable` with offset paging (or a page cursor when the store has no total), `AdminPager` (range,
  `nav` landmark, wraps at 360 px), `aria-sort` and a sort hint on each sortable header, `AdminStatusChip`
  for the status (Active shows a success icon), dates by `AdminFormat` in the admin time zone with the
  offset as a tooltip, a user name that falls back to the email or the ID, the row checkbox named after
  the user, "Select all on this page" with a count, a hint instead of disabled bulk buttons, "Clear
  filters" with the number of active filters and a "no user matches" empty state, a search icon with a
  helper text, URL values as `MudLink`, wrapping row actions. **User page:** the profile Save asks first
  (`AdminConfirmDialog` with the changed fields), the email change asks first with the old and the new
  address, Save shows why it is off (`AdminFormActions`), leaving with unsaved changes asks first
  (`NavigationLock`), success shows an `AdminToast` and an error an alert with `role="alert"`, "Never"
  for no sign-in, the user ID with a copy button (`AdminId`), `scope="row"` on the row headers, an
  "Email confirmed" chip, a not-found state with a link back to the list, date and time inputs in the admin
  time zone (the label shows the offset), the Back button with an icon. **Audit log:** `AdminDataTable` in
  cursor mode with Previous and Next that stay in place (disabled), the page size from the pager, an error
  state with a reference and "Try again" for the list and for the detail, filters in a form (Enter applies;
  the less used ones in "More filters"), a bad filter value stays in its field with an error, times and time
  filters in the admin time zone (the helper text names the offset), the actor as `AdminActorName`, IDs as
  `AdminId` (short ID with copy), the target of a user type links to the user page, changed keys show the
  field labels of a user type, outcome chips with distinct icons, the detail panel takes the focus and
  scrolls into view, the open row is marked (`aria-current`), the JSON boxes scroll, wrap and have a copy
  button. No public API change.

### Changed

- Entities: a one-column foreign key of a registered entity to another registered entity of the same
  context, which has a `Title`, now gets a reference without a `.Reference<T>` call: the list and the detail
  page show the title of the target row, and the form has the picker. **A list of an existing host can change
  (a key becomes a name); add `.NoReference()` on the field to keep the key.** Composite and shadow foreign
  keys, owned types, targets that are not registered or have no title are skipped without an error.
- **User list and audit log URLs:** the sort, the page and the page size of the user list are held by the
  table, not by the URL (`sort`, `dir`, `page`, `size` are ignored; the status and the Boolean and Choice
  filters stay in the URL). The audit log no longer reads `size`, `before` or `after`: the pager and the
  table hold the page size and the cursors; the filters and `entry` stay in the URL. The user list and the
  audit table load their first page after the first render, so a prerender shows the loading state and
  calls no store. Dates on both pages use `AdminFormat` (`yyyy-MM-dd HH:mm`, no seconds, no `UTC` suffix);
  the exact UTC time shows as a tooltip in the audit log. **The audit `from` and `to` filters now read
  and show the admin time zone** (they were UTC): an old bookmarked URL with a time of day shifts by the
  zone offset.
- CI and `scripts/check.sh` check the merged line coverage (`scripts/check-coverage.sh`): at least 90 %, and not more than 0.5 pp under `.quality/coverage-baseline`.

### Tests

- Flaky tests made deterministic (no longer a longer timeout): the form kit browser test checks Enter and Space on a
  drop zone with a click listener on its file input and sets files with `SetInputFilesAsync`, so it does not wait for
  the native file chooser event; the browser tests of the sign-in pages and the shell wait until the host answers,
  map `localhost` to the IPv4 address of the test server and repeat a navigation that fails with
  `ERR_NETWORK_CHANGED`; the sign-in page style test reads the page until its styles settle; the entity slow-query
  test runs on a fake clock and has no wall-clock limit; the billing grant timeout test advances the fake clock only
  after the call hangs; the user list clear-filters test waits for the search request before the click; the feature
  flag name test waits for the name check; the S3 test fixture waits until MinIO stores an object.

### Docs

- [ADR-0020](docs/adr/0020-1x-compatibility-policy.md): the compatibility policy of 1.x for the public API, the schema,
  dependency ranges, deprecation and reserved IDs.

### Tests

- An upgrade test on PostgreSQL, SQL Server and SQLite: the schema of 0.3.0 (PostgreSQL) and 0.5.2 gets rows in every
  table, the current migrations apply, and the current services read the rows back.
- A test that pins the SHA-256 of every shipped migration file, so a change to a shipped migration fails CI.

## [0.6.0] - 2026-12-14

This release adds the dashboard widget platform, the built-in user, health and subscription widgets, the
personal dashboard layout and the UI kit (shell, navigation, form kit, data kit). See
[docs/dashboard.md](docs/dashboard.md) and [docs/ui-kit.md](docs/ui-kit.md).

### Breaking

- `IAdminModuleBuilder` has a new member, `AddKeyedDashboardWidget`. A class that implements the interface
  (for example a test double) must add it. AdminKit is the only implementation in the packages.
- The module ID `system` is reserved for the built-in module (health widget). A host module with that ID
  stops the start. Rename the module.
- `AdminKit.StoreBilling` needs `StoreBilling.Entitlements` 1.1.0 or later (the range is `[1.1.0, 2.0.0)`).
  A host on 0.3.x or 1.0.x must upgrade StoreBilling first.
- SQLite hosts with the user widgets: the date columns that AdminKit reads (`CreatedAt`, `LastSignInAt`,
  `LockoutEnd`) need a `DateTimeOffset` value converter. It changes the column type from TEXT to INTEGER,
  so convert the existing rows first. Details: [docs/identity.md](docs/identity.md).

### Upgrade from 0.5

1. Update all AdminKit packages to 0.6.0 (they have the same version).
2. Apply the migrations (`admin-kit migrate`, or `ApplyMigrationsOnStart`). 0.6.0 adds the table
   `dashboard_layout` (one migration for each provider package; no code in the host). A host that grants
   the runtime role by hand must grant the new table (`admin-kit migrate --grant-to` does it).
3. Hosts that use `AdminKit.StoreBilling`: upgrade `StoreBilling.Entitlements` to 1.1.0 or later first, then
   add and apply the migration of your own `DbContext` that StoreBilling 1.1.0 needs for its statistics
   (`dotnet ef migrations add <Name>`). See [docs/store-billing.md](docs/store-billing.md). The subscription
   widgets count events from the time that the host runs 1.1.0.
4. Update any test double of `IAdminModuleBuilder`, and rename a module that uses the ID `system`.
5. SQLite hosts: read the converter note above before you use the user widgets.

### Added

- Subscription widgets in `AdminKit.StoreBilling` (`docs/store-billing.md`): `billing.active` (subscribers
  now, by store, with a trend of 14 days), `billing.activity` (new subscriptions, auto-renew turned off,
  expirations and churn rate for today so far, 7 days and 30 days, each against the period before),
  `billing.trials` (trial to paid, mature trials only) and `billing.dead-letters` (count and a link to the
  dead-letter page, with `UseDeadLetters`). They need `billing.read`, count production purchases with a
  checkbox for sandbox, use `Dashboard.TimeZone` for days, say that the metrics start at the StoreBilling
  1.1.0 upgrade, and are hidden when the store does not implement `ISubscriptionStatisticsQueries`.
  **Breaking:** `AdminKit.StoreBilling` now needs `StoreBilling.Entitlements` 1.1.0 or later (the range
  is `[1.1.0, 2.0.0)`, a manual change under ADR-0008). A host on 0.3.x or 1.0.x must upgrade StoreBilling first.
- `AdminStatChange`: the change between two values as the stat tile shows it (arrow, percent, text for a screen reader),
  for a widget that lists several changes. The user widgets and the subscription widgets use it.
- `IAdminWidgetAvailability`: a module hides one of its dashboard widgets when the host cannot supply its data
  (the health widget uses it too). A check that throws hides the widget and is logged.
- Data kit (ADR-0018, `docs/ui-kit.md`): `AdminDataTable<TItem>` with `AdminColumn<TItem>` (one server-paged
  callback with `AdminDataRequest` and `AdminDataPage<TItem>`; search, sort, offset or cursor paging, loading,
  empty and error states, a card layout under 480 px that keeps table semantics), `AdminPager`,
  `AdminStatusChip`, `AdminId` (short ID with copy), `AdminActorName` with the port `IAdminActorResolver`
  (admin names cached 60 s, user names only for a caller who holds `users.<key>.read`, never cached) and
  `AdminFormat` (dates in the dashboard time zone, numbers and sizes in the circuit culture). **In a
  multi-instance host a renamed admin shows the old name on the other instances for up to 60 seconds.**
- Dashboard layout of one admin (ADR-0017, `docs/dashboard.md`): a "Customize" button opens an edit mode
  where the admin shows or hides each widget and moves it up or down, then saves, cancels or resets to
  the default layout. The layout is personal, is not in the audit log and never adds a widget that the
  host disabled or that the admin may not see. New table `dashboard_layout` (one migration for each
  provider). No public API.
- Form kit (ADR-0015 addendum, `docs/ui-kit.md`): `AdminFormSection` (title, help, one or two columns,
  footer), `AdminFormActions` (primary and cancel buttons, `Busy`, `DisabledReason` linked with
  `aria-describedby`, optional sticky bar), `AdminFileInput` (drop zone over a native input, limits for
  type, size and count, `OnFiles` and `OnRejected`), `AdminImagePicker` (one image, preview of at most
  1 MiB from a data URL checked by its first bytes) and `AdminDateField` (`DateOnly?`, ISO format).
  `AdminSelectedFile` hands over a file only through `OpenAsync`, which checks the size limit again.
  `AdminButton` takes extra `aria-*` and `data-*` attributes (other keys are dropped). New spacing tokens `--adminkit-space-1..6` and the classes
  `adminkit-stack`, `adminkit-row`, `adminkit-grid-2`. The Files and Feature flags pages use the kit and
  have no inline `style` any more. The type check of the kit is a filter for the admin, not a security
  check: the host verifies the file signature.
- Health widget `system.health` on the dashboard: each check of `HealthCheckService` with its
  status, duration and description, plus the AdminKit version. It has its own permission
  `system.health` (granted to Admin, sensitive: an MFA session), loads after the first render with a 10-second limit, keeps the
  result for `Dashboard.CacheDuration`, never shows exception text, and is hidden when the host did not
  register health checks. New built-in module `system`; **Breaking:** the module ID `system` is
  reserved; a host module with that ID now stops the start.
- Built-in user widgets on the dashboard (`docs/dashboard.md`): for each user type whose store
  implements `IAdminUserStatsStore`, five widgets `users.<type>.new`, `.active`, `.blocked`,
  `.unconfirmed` and `.latest` for admins with `users.<type>.read`. New users (today against
  yesterday, the same weekday last week and the same day last month at the same elapsed time; 7 and
  30 days against the days before; all time; a 30-day chart), recently active users (24 hours, 7 and
  30 days, stickiness, a snapshot from the last sign-in), blocked users, unconfirmed e-mail and the
  latest registrations with a link to the user card. A widget is hidden when the store does not
  support its parts. The new public type is the component `AdminKit.Users.UserStatsWidget` (a
  building block of the dashboard; not for direct use).
- User stats store: optional `IAdminUserStatsStore : IAdminUserStore` (`Supported` as
  `AdminUserStatsParts`, `CountCreatedAsync`, `CountCreatedPerDayAsync` with `AdminDayCount`,
  `CountActiveAsync`, `CountBlockedAsync`, `CountUnconfirmedEmailAsync`, `LatestCreatedAsync`) for
  dashboard counts computed in the database. The Identity store implements it from `CreatedAt` and
  `LastSignInAt` (a part with no mapping is not in `Supported`). On SQLite the date columns need a
  value converter (`docs/identity.md`). The converter changes the column type from TEXT to INTEGER,
  so convert existing rows first (a migration or a table rebuild, also for `LockoutEnd`), and store
  `DateTimeOffset` values in UTC.
- Dashboard widget platform (ADR-0016, `docs/dashboard.md`): `AddKeyedDashboardWidget` gives a widget a
  stable ID `<module>.<key>` and a default order and width (`AdminWidgetWidth.Third`, `TwoThirds`, `Full`).
  The host sets `Enabled`, `Order`, `Width` and `Parameters` for a widget ID with
  `o.Dashboard.Widget(id, ...)`, and sets `o.Dashboard.TimeZone` (IANA ID, default UTC) and
  `o.Dashboard.CacheDuration` (1 to 5 minutes, default 2). An unknown widget ID, a bad zone, a bad
  duration or a parameter name without a `[Parameter]` stops the start. A widget reads
  `AdminWidgetContext` (cascading), `AdminDashboardTimeZone` and `AdminWidgetCache` (a process-local
  result cache over `IMemoryCache`, which `AddAdminKit` now registers). New components
  `AdminStatTile` (value, change in percent with an arrow, a dash when the earlier value is 0 or
  missing, optional sparkline) and `AdminTrendChart` (inline SVG with a text alternative).
- UI kit for module pages (ADR-0015, `docs/ui-kit.md`): `AdminConfirmDialog` (a scoped service,
  `ConfirmAsync`), `AdminToast` (`Success`, `Info`, `Warning`, `Error`), `AdminStateView`
  (`Ready`, `Loading`, `Empty`, `Error` with a reference and "Try again") and `AdminButton` with four
  kinds (`Primary`, `Secondary`, `Danger`, `Quiet`). `AdminPage` has `BackHref` and `BackLabel`.
  The layout now has the dialog and snackbar providers.

### Changed

- CI: a failed test is re-run once (`scripts/test-retry.sh`, xUnit on VSTest). A test that passes on
  the re-run is reported as flaky in the job summary and does not fail the job; a test that fails
  again fails the job. Only the failed tests are re-run. Test artifacts are kept for 7 days.
- **Breaking for test doubles:** `IAdminModuleBuilder` has a new member, `AddKeyedDashboardWidget`. A
  class that implements the interface in a test must add it. AdminKit is the only implementation
  in the packages.
- Menu and layout: every menu entry has an icon (a default one when the module gives none), so the
  texts align; group titles are plain labels of one style (all groups are open); a filter field at the
  top of the menu (Ctrl+K) narrows entries and groups; the menu has an accessible name and a "Skip to
  content" link is the first stop of the Tab key; the drawer is closed on a phone and closes after a
  click on an entry; the sign-out link moves into the drawer below 600 px; the 404 and access-denied
  pages have a "Go to the dashboard" button; the user button has an accessible name; the reconnect
  banner has `role="alert"`.
- An unhandled page error shows the error view with a reference (the correlation ID, also in the
  log), a "Try again" button and a link to the dashboard. The exception text is not shown.
- Buttons: the label of each filled button keeps 4.5:1 contrast on hover in light and dark mode,
  and a disabled button has a muted fill, a dashed border and the not-allowed cursor.
- MudBlazor 9.15.0 (was 9.14.0). Dependabot no longer changes the `StoreBilling.Entitlements` and
  `AWSSDK.S3` ranges (ADR-0008: the lower bound is the oldest supported version) and keeps `Microsoft.Bcl.*`
  on major 10.

## [0.5.2] - 2026-12-11

### Added

- `AdminKit.FeatureFlags`: `IAdminFeatureFlagCatalog`, a read-only view of the declared flags (key, type,
  public, default, live options types, dynamic key settings), and `IAdminFeatureFlagRuleEvaluator`, which
  checks a proposed change as the admin page does (live options validators, then the rules; only the errors that the change introduces) and returns errors and warnings (#105). A host uses both in its
  tests, without reflection. No behavior change. See "Test your flags" in `docs/feature-flags.md`.

## [0.5.1] - 2026-12-11

### Fixed

- `AdminKit.StoreBilling` accepts StoreBilling 1.x (#102). The `StoreBilling.Entitlements` range is now
  `[0.3.0, 2.0.0)`, so a host on StoreBilling 1.0.0 no longer gets NU1608. The unit tests run on 0.3.0
  and the host tests on 1.0.0.
- `docs/store-billing.md` and the start check message show the EF Core store call for both StoreBilling
  versions (#102).

### Changed

- `AdminKit.StoreBilling` requires StoreBilling 0.3.0 or later. A host on StoreBilling 0.2.x upgrades
  StoreBilling first (#102).

## [0.5.0] - 2026-12-10

### Added

- Feature flags (#95, ADR-0014), part 4: the package `AdminKit.FeatureFlags` is packed and published with
  the other packages (eleven packages in a release). A host built from the packed packages changes a
  declared key, makes a dynamic key and reads `/remote-config`; the page is checked at 360 and 1280 px.
  The sample host declares keys of four types, allows dynamic keys, uses `AddLiveOptions` and maps the
  client endpoint. The guide [docs/feature-flags.md](docs/feature-flags.md) now covers the install,
  `AddLiveOptions`, the worker reader, `LaterSources`, test hosts, the permissions and troubleshooting.
- Feature flags (#95, ADR-0014), part 3: value types, dynamic keys and the client endpoint. A host can
  declare string, integer, number and JSON keys (`AddString`, `AddInteger`, `AddNumber`, `AddJson`) with
  limits (`MaxLength`, `Pattern`, `Min`, `Max`, `MaxBytes`, `Validate`); every path checks the type and
  the limits, and the page has an editor for each type with its error under the field. `Public` marks a
  key for the client endpoint. `AllowDynamicKeys` (off by default; prefix `RemoteConfig`, 200 keys,
  1 MB) lets an admin with `flags.manage` make typed keys on the page with no deploy, change their
  description, public switch and limits, and delete them (audit `flags.create`, `flags.schema`,
  `flags.delete`). A dynamic key never replaces a declared key or a configuration value: the start,
  the create and the poller check it. There is no rename. `MapAdminKitRemoteConfig(pattern)` gives the
  public keys as JSON with an `ETag` and 304; it needs authorization by default. A JSON key with child
  keys in the configuration stops the start.
- Feature flags (#95, ADR-0014), part 2: the page `/flags` for bool flags. It lists the declared keys
  by group with the value, the source (Override, Configuration, Code default, Not set), the last change
  and the rule errors and warnings. An admin with `flags.manage` changes or resets a key in a panel
  with a required reason; a rule error blocks the save, a warning needs a confirmation, and a
  conflict loads the row again and keeps the typed text. An admin with `flags.view` only sees no
  control; a session without MFA sees the controls and gets the step-up link on use. Keys that are not
  declared are listed with Reset only. `AdminFeatureFlagsBuilder.UseStrings<T>()` makes descriptions
  and groups resource keys. The page needs the menu item "Feature flags" in the group Administration.
  Also: a poller that a host disposes twice no longer throws.
- Feature flags (#95, ADR-0014), part 1: the data and the runtime of `AdminKit.FeatureFlags`, with bool
  flags and no page yet. The host declares each key in code
  (`AddFeatureFlags(builder.Configuration, f => f.AddFlag(...))`); only declared keys can change, and
  a key name that looks like a secret stops the start. The overrides are in the new table
  `feature_flag_overrides` (migration `FeatureFlagOverrides` for PostgreSQL, SQL Server and SQLite;
  a new table only). A configuration source applies them; each process reads the table every
  `ReloadInterval` (default 30 s) with a read budget of 5 s, so a change applies everywhere within
  35 s. `AddLiveOptions<T>(section)` makes `IOptions<T>` show the current value and checks a change
  against the validators of `T`. `Requires`, `RequiresConfiguration` and `AddRule<T>` refuse a change
  or ask for a confirmation. A write reads the table fresh, then writes under a database lock with a
  version check of all rows, and writes its audit entry (`flags.set`, `flags.reset`) in the same
  transaction. Permissions `flags.view` and `flags.manage` (MFA session). A worker uses
  `AddAdminKitFeatureFlagReader`. A host that grants the runtime role by hand must grant the new
  table; `admin-kit migrate --grant-to` does it.
- Files module (#88), part 4: package tests for the Files packages. A host built from the packed `AdminKit.Files`
  packages (not project references) signs in, uploads a file to the local store, copies its URL and
  loads it through `UseAdminLocalFiles`; the page is checked at 360 and 1280 px. A host that references
  `AdminKit.Files.AzureBlob` and `AdminKit.Files.S3` builds, and starts with each registration.
- Files module (#88), part 2: the package `AdminKit.Files.AzureBlob` (`UseAzureBlob`): a blob container as the
  file store, with create-only writes (`If-None-Match: *`), folder marker blobs, an optional key
  prefix, `Content-Type`, `Cache-Control` and `Content-Disposition` on upload, and retry and time-out
  options. It references `Azure.Storage.Blobs` and `AdminKit.Files` of the same version. Guide:
  [docs/files.md](docs/files.md#azure-blob-storage).
- The store contract says that the order across the pages of a listing is the order of the storage
  (folders first only inside a page). The local store still lists folders first over all pages.
- Files module (#88), part 3: the package `AdminKit.Files.S3` (`UseS3`): AWS S3, Cloudflare R2 and MinIO as
  the file store, with create-only writes (`If-None-Match: *`, or a `HEAD` check with
  `ConditionalWrites = false`), folder marker objects, an optional key prefix, `Content-Type` and
  `Cache-Control` on upload, path-style addressing, a ready `IAmazonS3` from the host, and time-out and
  retry options. It references `AWSSDK.S3` and `AdminKit.Files` of the same version. Guide:
  [docs/files.md](docs/files.md#s3-cloudflare-r2-and-minio).
- Database provider packages (#86, ADR-0012): `AdminKit.PostgreSql` (`o.UseNpgsql`),
  `AdminKit.SqlServer` (`o.UseSqlServer`; SQL Server 2019 or later and Azure SQL Database) and
  `AdminKit.Sqlite` (`o.UseSqlite`; small or local hosts). Each package has the dialect of its
  database and its own migrations, and depends on the same version of `AdminKit`.
- SQL Server: row locks with `UPDLOCK, ROWLOCK`, application locks (`sp_getapplock`), the audit
  guard as T-SQL triggers with a `TRUNCATE` guard table, `admin-kit migrate --grant-to <user>`
  with `DENY` on the audit and history tables, and rights checks (before the grant and at start)
  from the effective permissions: `ALTER`, `CONTROL` and `TAKE OWNERSHIP` on the audit table and
  the schema, `IMPERSONATE` on the schema owner, the migration user and `dbo`, database-wide rights
  and the fixed roles. The audit IP is `varbinary(16)` with a byte-range network filter. Key
  strings use a binary collation (case-sensitive, as on PostgreSQL); times are
  `datetimeoffset(6)`.
- SQLite: tables with the prefix `admin_`, times as `INTEGER` UTC microseconds, the database write
  lock in place of row and advisory locks, and guard triggers. SQLite has no roles, so it cannot
  stop a process that can write the database file from changing the audit log: the start logs it,
  and `--grant-to` and `MigrationsGrantTo` are refused.
- `scripts/add-migration.sh` adds a migration for the three providers.
- The runtime role name of `--grant-to` and `MigrationsGrantTo` is refused before any SQL when it
  is longer than the database limit (PostgreSQL 63 bytes, SQL Server 128 characters): the driver
  or the server cuts a longer name, which could then match another role.

### Changed

- **Breaking:** `AdminKit` has no database driver; it references
  `Microsoft.EntityFrameworkCore.Relational`. `AdminKitOptions.UseNpgsql` moves to the new package
  `AdminKit.PostgreSql` as an extension method with the same signature, in the namespace of
  `AddAdminKit` (`Microsoft.Extensions.DependencyInjection`). Steps for a PostgreSQL host:
  1. Add the package `AdminKit.PostgreSql` with the same version as `AdminKit`.
  2. Build: `o.UseNpgsql(connectionString)` compiles without a change. A library compiled
     against 0.4 that calls `UseNpgsql` must be compiled again.
  3. Run the migrations (`admin-kit migrate`, or the migrate step of your host). 0.5.0 adds the
     table `feature_flag_overrides` (migration `FeatureFlagOverrides`, for every provider). The
     switch to the provider package changes no migration ID, history table or schema, but this new
     table must be created. A host that grants the runtime role by hand must grant it too.
- Entity search on a host context escapes `[` (a character class on SQL Server) and uses `LIKE`
  on a provider other than PostgreSQL. Write errors (duplicate, in use, missing reference) are
  read for PostgreSQL, SQL Server and SQLite contexts.
- The single-statement `UPDATE`s of sign-in, enrollment and recovery codes are LINQ
  `ExecuteUpdate` calls; the attempt reservation is one conditional `UPDATE` and a read of the
  locked row in the same transaction. The behaviour does not change.
- Microsoft.* packages of .NET 10 are on 10.0.16 (security release of 2026-12-10).
- Files module (#88), part 1: the package `AdminKit.Files` with the page `/files`, the permissions
  `files.view`, `files.upload` and `files.delete`, the storage port `IAdminFileStore`, the local
  file system store (`UseLocalFileSystem`, `UseAdminLocalFiles`), folders, multi-file upload with
  drag and drop, image preview, copy URL, delete with a confirmation, name normalization, a size
  limit and an allow list of file types (extension and first bytes must match; HTML, SVG and script
  are never allowed), and audit of upload and delete. It uses no database. Guide:
  [docs/files.md](docs/files.md). The Azure Blob and S3 stores follow in their own packages.
- `IAdminModuleBuilder.AddImageSource(origin)` (default interface member, so a type that implements
  the interface still compiles): lets a module allow images from one origin in the `img-src` of the
  admin Content Security Policy. It accepts an origin only.

## [0.4.0] - 2026-12-06

### Added

- Host entities, part 3 (#14): the write hook `IAdminEntityHandler<TEntity>` with
  `AdminEntityChange<TEntity>`, `AdminEntityResult` and `AdminEntityError` in
  `AdminKit.Abstractions`, registered with `AdminEntityOptions.UseHandler<THandler>()` (keyed
  scoped by the entity key). With a handler, create, update and delete call the host code instead
  of the context; AdminKit still checks the values, the permission and the scope of the row, and
  audits (`rejected` for a refused change). A member field without a public setter is then
  writable with `AdminEntityField.Editable()`, and `Create` needs no parameterless constructor.
  `AdminEntityField.Reference<TTarget>(display, search)` shows a foreign key as the display text
  of the target row (list, detail page) and as a search select on the form (10 matches); the
  start checks the foreign key. A registered target entity limits the rows to its base scope and
  needs its read permission. A computed `AdminLatLng`
  field now has two number inputs (latitude, longitude) on the form.
- Host entities, part 4 (actions and export) (#14): actions on entity rows with the new target
  type `AdminEntityRef(EntityKey, Id)` and `AdminActionDefinition.EntityKey`
  (`AdminEntityOptions.AddAction(...)`, or `IAdminModuleBuilder.AddAction<AdminEntityRef>` in a
  module). The runner checks `entities.<key>.read` too and runs a target only when the entity
  finds the row (query filters, `e.Query`, not soft-deleted); else the target is failed with
  `not_found`. The list has a selection column, a bulk bar and row bars, the detail page a row
  bar. Built-in bulk action `entities.<key>.delete`. With a named soft-delete filter: a "Show
  deleted" switch on the list and the row action `entities.<key>.restore` (audited; not for an
  entity with a handler, whose bulk delete calls the handler). CSV export:
  `AdminEntityOptions.ExportMaxRows` (default 100,000) and `ExportTimeout` (default 5 minutes),
  a single-use ticket bound to the session, the endpoint `GET {prefix}/entities/<key>/export`,
  RFC 4180 with a BOM, CSV injection protection by cell origin, reference display texts by the
  rules of the list, no sensitive member, and an audit
  entry `entities.<key>.export` with counts and keys only.

### Changed

- Module rule V14: an action targets `AdminUserRef` or `AdminEntityRef` (was `AdminUserRef`
  only). An action on entity rows needs `EntityKey` (a registered entity) and no `UserType`; an
  action on app users has no `EntityKey`. No change for a host that starts on 0.3.
- The confirmation of an action (user and entity pages) has an outlined reason field and an
  outlined Cancel button, like the other forms.

## [0.3.0] - 2026-12-06

### Added

- Host entities, part 1 (reads) (#14): `AdminKitBuilder.AddEntity<TContext, TEntity>(key, ...)`
  registers an entity of the host EF Core `DbContext` in the built-in module `entities`, with
  `AdminEntityOptions<TEntity>`, `AdminEntityColumn<TEntity, TValue>`,
  `AdminEntityField<TEntity, TValue>`, `AdminEntityChildren<TEntity, TChild>` and
  `AdminEntityCount`, and in `AdminKit.Abstractions` `AdminEntityOperations`, `AdminFilterKind`
  and `AdminLatLng`. The pages `/entities/<key>` (list with search, filters, sort, paging and an
  optional count) and `/entities/<key>/details?id=` (fields and read-only child tables), the
  permissions `entities.<key>.read|create|update|delete|export` (export sensitive), a menu link in
  the group Data, sensitive members (`***`, never searched, filtered or sorted) and start checks
  against the EF model. AdminKit adds no table and no migration. Guide: `docs/entities.md`.
  Writes, actions and CSV export follow in the next releases of 0.4.
- Host entities, part 2 (writes) (#14): the pages `/entities/<key>/new` and
  `/entities/<key>/edit?id=`, and a delete with a required reason on the detail page. Validation
  from the EF model (required, length, precision), DataAnnotations, the field rules
  `AdminEntityField.Required()`, `MaxLength(n)`, `Range(min, max)`, `Pattern(regex, message)` and
  the row check `AdminEntityOptions.Validate(...)` (with `AdminEntityValidation` in
  `AdminKit.Abstractions`) or `IValidatableObject`. Writes go through the host context; an update
  or delete first finds the row through the query filters, `e.Query` and the soft-delete filter,
  and a concurrency token of the model (for example `xmin`) stops a stale update.
  `AdminEntityOptions.SoftDelete(member, queryFilterName)`, a computed field with a setter
  (`Field(key, get, set)`), `AdminEntityField.Multiline()`. Every write is audited
  (`entities.<key>.create|update|delete`): the changed field keys only, values for fields with
  `AdminEntityField.AuditValues()`, the row title for a delete. `uint` and `ulong` members are
  numbers.
- `AdminAuditResult.Created(targetId, after, reason)` and `AdminAuditResult.TargetId`: a call in
  `WriteAroundAsync` that makes a new object gives its ID to the result entry.
- The module ID and the route segment `entities` are reserved for the built-in module of the host
  entities. A host module with the ID `entities`, or a menu group with that ID, now stops the
  start.
- `AdminKitOptions.PrimaryColor` (`#RRGGBB`, optional, default `#4F46E5`): the brand colour of
  the shell and the sign-in pages. AdminKit makes the dark-mode variant and corrects a colour with
  too little contrast. Another format stops the start.
- `AdminPage.Subtitle`: an optional line under the page title.
- Subscriptions module: Stripe in the catalog form. The product ID is the Stripe product
  (`prod_...`) and the plan ID is the Stripe price (`price_...`); the offer field is hidden. An add
  with a `price_...` product ID or with an offer ID is refused. Stripe purchases show in the
  purchases card and give access by the same rules as the other stores (#13).

### Changed

- Subscriptions module: `StoreBilling.Entitlements` range `[0.2.0, 0.4.0)`, so a host can use StoreBilling
  0.3.0. The unit tests run on 0.2.0 and the host tests on 0.3.0.
- The admin shell and the pages after sign-in have a new design instead of the MudBlazor
  defaults: one theme from the brand colour with neutral surfaces, light and dark from the system
  setting (also on static pages, with no light flash); an app bar with the surface colour, a
  bottom border, the logo and the product name; a menu with section headers and a clear selected
  state; a page header with title, subtitle and actions; flat cards and tables with thin
  borders; outlined inputs and secondary buttons; buttons without upper case.
- Role editor: the permissions are cards per module. The editable form shows a check box row for
  each permission with its description, a "sensitive" badge and a selected count; a read-only
  role shows its permissions as chips, not as a bulleted list.
- The sign-in pages use the same neutral colours and font as the shell.
- Browser tests (Playwright) for the pages after sign-in (dashboard, admins, admin details,
  invite, roles, role editor, read-only role, audit log, users, user details, 404) at 360 and
  1280 px in light and dark mode, and for the sign-in and 404 pages of a host built from the
  packed package.

## [0.2.2] - 2026-12-05

### Added

- `AdminKitOptions.ProductName` (default "AdminKit") and `AdminKitOptions.LogoUrl` (optional): the
  host's product name and logo in the sign-in header, the app bar and the browser tab title (#73).
  `LogoUrl` must be a root path of the own origin or a `data:image/` URL (the admin CSP); another
  value stops the start.
- Browser tests (Playwright, Chromium) for the styles of every static sign-in page at 360 and
  1280 px, light and dark: visible inputs and buttons, the stylesheet and the theme applied, no
  horizontal overflow, the product name in the header.

### Fixed

- The static sign-in pages (login, MFA, enrollment, recovery, setup, invitation, password reset,
  step-up) showed inputs without a border and a button that looked like text: MudBlazor's reset
  removed their styles (#73). The pages now have a finished design that follows the shell theme:
  labelled inputs with border, hover and focus states, a full-width primary button, error and
  notice boxes, a centred card that works at 360 px, and dark mode through
  `prefers-color-scheme`.

## [0.2.1] - 2026-12-05

### Fixed

- A host from the NuGet package with no Razor components of its own got no
  `_framework/blazor.web.js` (404 on `/admin/_framework/blazor.web.js`; the sample host used a
  project reference and hid it) (#70). The SDK reads `RequiresAspNetWebAssets` in the restore, and a
  package cannot set a property for the restore, so the host sets it in its project file
  ([getting-started.md](docs/getting-started.md#1-install)). The package now ships
  `buildTransitive/AdminKit.targets`: a web project without the property gets the build warning
  `ADMINKIT001` with the fix (set `AdminKitSuppressWebAssetsCheck` to `true` to silence it).
- `README.md` and `docs/getting-started.md` said that no package is published.

### Added

- The new project `tests/AdminKit.PackageTests` builds a host from the packed `.nupkg` (a local feed
  and a clean NuGet cache, no project reference) and checks that
  `/admin/_framework/blazor.web.js` answers 200 and that the warning shows when the property is
  missing.

## [0.2.0] - 2026-12-05

New package `AdminKit.StoreBilling`: the subscriptions module over StoreBilling.Entitlements
(catalog view and edit, the user's subscriptions tab with manual grants and revoke, the
dead-letter view). Guide: [docs/store-billing.md](docs/store-billing.md).

### Added

- New package `AdminKit.StoreBilling` (#12, part 1): the subscriptions module, the admin UI
  over `StoreBilling.Entitlements` (version range `[0.2.0, 0.3.0)`). The host registers
  StoreBilling itself (`services.AddStoreBilling().AddEntitlements(...)` with a store) and adds
  the module with `AdminKitBuilder.AddStoreBilling(b => b.MapUserType("customer"))`.
  `AdminStoreBillingOptions`: `MapUserType(userType, subjectType)` (the subject ID is the AdminKit
  user ID; two user types cannot share a subject type) and `OperationTimeout` (1 second to 5
  minutes, default 30 seconds). The module `billing` adds the permissions `billing.read` (Admin,
  Manager), `billing.grant` (Admin, needs MFA) and `billing.catalog` (no default role, needs MFA),
  the menu group Billing and the read-only catalog page `/billing/catalog` (products, entitlements
  and features of the host catalog; without an `IEntitlementCatalogStore` it says that the catalog
  comes from the application code). Every StoreBilling call runs in its own scope with the
  timeout. The start fails without `IEntitlementService` and `IEntitlementStore`.
- Subscriptions (#12, part 2): catalog edits. With an `IEntitlementCatalogStore` and
  `billing.catalog` (MFA), the catalog page has inline forms to add, change and remove a product
  (store, product ID, optional plan and offer ID, display name, entitlements), an entitlement
  (key, display name, features) or a feature, with an optional reason. A key and a product tuple
  do not change after the add. A remove is refused while a reference exists. One change is one
  save through `SaveCatalogAsync` with the version that the page showed: a stale version saves
  nothing, loads the catalog again and asks for the change again. Every change is audited as
  `billing.catalog.update` (target `billing_catalog`) with the row before and after, and the
  results `succeeded`, or `failed` with `conflict`, `not_found` or `invalid`.
- Subscriptions (#12, part 3): the "Subscriptions" tab on the user detail page of each mapped
  user type (`billing.read`). Three cards load after the first render, each with its own
  loading, empty and error state: access now (active entitlements with end and source, features,
  a warning for entitlements that are not in the catalog), store purchases (store, environment,
  kind, products, state, expiry, grace period, "gives access", "replaced", times and the store
  key; a Google Play purchase token shows only its last 4 characters, and the account token is
  never shown, logged or audited) and manual grants (state active, scheduled, ended or revoked),
  25 rows a page. With `billing.grant` (MFA), inline forms grant an entitlement (start now or
  later, end after 7, 30, 90 or 365 days, on a date, or no end with a confirmation; required
  reason of 1 to 500 characters) and revoke an active or scheduled grant (required reason).
  `GrantedBy` and `RevokedBy` are `admin:<admin ID>`. A revoke first finds the grant among the
  user's own grants, so the grant of another user is `not_found`. The writes are audited on the
  user as `billing.grants.create` and `billing.grants.revoke`. The submit button is disabled
  while a write runs, and after a write timeout the grants load again before the next submit.
  `MapUserType` now needs a registered user type (the start fails otherwise).
- Subscriptions (#12, part 4): the dead-letter view. The host implements
  `IAdminBillingDeadLetterStore` (`ListAsync` with `AdminBillingDeadLetterQuery`: store filter,
  zero-based page, page size 1 to 100; returns `AdminBillingDeadLetterList` with
  `AdminBillingDeadLetter` items, which have no payload member) over its own notification inbox
  and registers it with `AdminStoreBillingOptions.UseDeadLetters<TStore>()` (scoped, once). The
  menu group Billing then gets "Dead letters": the page `/billing/dead-letters` (`billing.read`)
  shows received at, store, environment, kind, notification ID (first 200 characters), attempts,
  dead lettered at and the last error (first 2,000 characters, plain text), with a store filter
  and paging (25, 50, 100; `HasMore` when the store gives no total count). View only: no requeue or discard. Items
  with an empty or too long ID are skipped and extra items are dropped, with a warning. Without a
  dead-letter store the page says that dead letters are not set up. New host guide
  `docs/store-billing.md`; the sample host registers StoreBilling with the in-memory store and a
  sample dead-letter store, and maps its `customer` user type (the "Subscriptions" tab).

### Changed

- `AddUserTab<TComponent>`: a component is a tab once per user type (start check V16). A module
  can register one tab component for several user types; a registration for every user type
  (`userType: null`) stays the only registration of that component.

## [0.1.0] - 2026-12-05

First release. Packages: `AdminKit`, `AdminKit.Abstractions`, `AdminKit.Identity`.
Embedded admin panel for ASP.NET Core (net10.0, PostgreSQL): admin sign-in with MFA, lockout
and step-up; permission-based roles; audit log; module API (pages, menu, permissions, user tabs,
dashboard widgets, actions); app user management through `IAdminUserStore`, with a ready store
for ASP.NET Core Identity. Getting started: [docs/getting-started.md](docs/getting-started.md).

### Added

- New package `AdminKit.Identity` (#9, part 1: reads): app user types over ASP.NET Core
  Identity. `AdminKitBuilder.AddIdentityUsers<TUser>(key, filter, configure)` and the
  `AddIdentityUsers<TUser, TKey>` overload register a type over `UserManager<TUser>` with a
  required filter, which the store applies to every query, every lookup by ID and the result of
  a custom search. `AdminIdentityUserOptions<TUser>`: display name, created and last sign-in
  members, field mappings (`MapField`), custom search, `CountTotal`, and the sender callbacks of
  the later write actions. Built-in fields from `IdentityUser<TKey>`; canonical IDs only (for
  example `026` or a `Guid` in upper case is "not found"); prefix search on the normalized user
  name and email or the exact ID; filters, sort and paging; a user is blocked when its lockout
  ends in the year 9999 or later. Start checks for the mappings, the filter (it must not read a
  member that the store writes), the senders, the token providers and lockout support.
- `AdminKit.Identity` (#9, part 2: writes): the store implements every capability. Profile
  edit in one save (a new security stamp when the user name changes; a duplicate or invalid user
  name shows on the field; a stale version is a conflict). Change email: a token to the host's
  `SendEmailChangeConfirmation` and a notice without a token to `NotifyOldEmail`; nothing is
  saved until the user confirms. Password reset: a token to `SendPasswordReset`, only to a
  confirmed email or phone number. Block and unblock through lockout and a new security stamp,
  then the optional `OnBlockChanged`. New `AdminIdentityCallbackException`: a host callback that
  throws gives this exception without the original text, inner exception or data (they can hold
  the token). The built-in field labels and the store messages are in the package strings
  (`identity.*` keys). An editable field on an account-security member (`Email`,
  `EmailConfirmed`, `PhoneNumberConfirmed`, `PasswordHash`, the stamps, the lockout members,
  `TwoFactorEnabled`, `Id`, the normalized names) fails the registration. Guide: `docs/identity.md`.

- Sample host and getting-started guide (#10): `samples/AdminKit.Sample` is a runnable host on
  the docker-compose PostgreSQL with one custom module (`samples/AdminKit.Sample.Module`: page,
  menu item, permissions, user tab, dashboard widget, action) and two user types (`customer` on an
  EF Core table with edit, email change, password reset and block; `partner` in memory, block
  only), seeded in Development. New `docs/getting-started.md`; `docs/modules.md` gets a section on
  the module project. The sample also has a third user type, `member`, over ASP.NET Core
  Identity (`AdminKit.Identity`, own tables in the schema `members`), and the getting-started
  guide has an "ASP.NET Core Identity" section (#9).
- App users (#8, part 1): the user store contract in `AdminKit.Abstractions`
  (`IAdminUserStore` with `SearchAsync` and `FindAsync`, the optional capability interfaces
  `IAdminUserProfileStore`, `IAdminUserEmailStore`, `IAdminUserPasswordStore`,
  `IAdminUserBlockStore`, and their data types), and
  `AdminKitBuilder.AddUserStore<TStore>(key, configure)` with `AdminUserTypeOptions`. Each type
  gets the permissions `users.<key>.read` and one per capability (`.edit`, `.change_email`,
  `.reset_password`, `.block`; the last three need MFA), a menu link in the group Users and the
  list page `/users/<key>` (search, filters, sort, paging; the search text never goes into the
  URL). Store calls run in a new scope with the acting admin, with a timeout per type. Start
  checks for keys, fields, capabilities and the timeout.
- App users (#8, part 2): the user detail page `/users/<key>/details?id=<id>` (header with the
  pending email, every field, the user tabs of modules), the profile edit form (only the changed
  fields go to `IAdminUserProfileStore.UpdateProfileAsync`, with the version of the loaded user
  and an optional reason) and the email change (`IAdminUserEmailStore.RequestEmailChangeAsync`,
  with a required reason; needs an MFA session). The field checks run in the form and again on
  the server. Before a write, AdminKit checks `users.<key>.read` and the write permission on the
  database, and calls `FindAsync` of the same store: a user that the store of the type does not
  find is not changed. Both writes are audited as `users.<key>.edit` and
  `users.<key>.change_email` (attempted, then succeeded or failed with `not_found`, `invalid`,
  `conflict`, `rejected` or the exception type); the audit holds field keys, values only of
  fields with `AuditValues`, and never an email address or a store message.
- App users (#8, part 3): the actions `users.<key>.block` and `users.<key>.unblock` (with
  `IAdminUserBlockStore`, permission `users.<key>.block`, on a row, the detail page and a
  selection of at most 100 users) and `users.<key>.reset_password` (with
  `IAdminUserPasswordStore`, row only). Each needs a confirmation, a reason and an MFA session,
  runs through the module action runner (permission check per user on the database path, the
  `FindAsync` guard, the store timeout) and is audited per user as attempted, then succeeded
  (`after` `{ "blocked": bool }` for block and unblock) or failed with the error code or the
  exception type; the store message is shown, never audited. The user list gets a selection
  column with a bulk action bar and a row action bar per user; the detail page gets the row
  action bar. A module action on users with a `UserType` that no `AddUserStore` registers now
  stops the start.
- Admin management (#4): `/admins` (admins with roles, MFA, status and last sign-in; open
  invitations with revoke), `/admins/invite` (email and roles; the one-time link is shown once)
  and `/admins/{id}` (roles, deactivate, reactivate, delete, unlock, password reset link, MFA reset,
  sign out everywhere, each after a confirmation). The last active SuperAdmin cannot be
  deactivated or deleted, also with parallel requests; an admin cannot deactivate or delete the
  own account; a change by another admin in between is refused.
- One-time links: invitation accept (`/invite`) and password reset (`/reset-password`) with the
  token in the URL fragment and a two-step form; the invitation checks the inviter again at
  accept. `/setup` creates the first SuperAdmin with a token from `admin-kit setup-token`. No email
  is sent.
- `/step-up`: a session without MFA confirms a code before a sensitive page or action. Pages and
  actions that need MFA now send the browser there instead of showing a sign-out hint.
- Own profile (`/profile`, `/profile/mfa`): display name, password change, authenticator
  (re-)enrollment, new recovery codes, sign out the other sessions.
- Module API, part 1 (#7): `IAdminModule` and `IAdminModuleBuilder` in `AdminKit.Abstractions`
  (`UseStrings<TResources>()`, `AddPermission`, `AddPages`, `AddMenuGroup`, `AddMenuItem<TPage>`),
  and `AdminKitBuilder` with `AddModule<T>()` and `AddModule(instance)`. `Configure` runs once, in
  `AddModule`. The built-in features `roles`, `admins` and `settings` are modules on the same API;
  their permission names do not change. The menu is built from the modules, with the core group
  Administration (`admin`).
- The menu and the role editor show module titles, permission descriptions and module names
  through the strings of their module (`UseStrings`), never through the AdminKit strings; without
  module strings the text shows as it is.
- Module start checks in one `OptionsValidationException`: module ID rule and uniqueness, display
  name, reserved IDs (built-in module IDs, `admin`, `auth`, `setup`, built-in route segments), no
  `AddPages` with the `AdminKit` or the host application assembly, a page assembly added once and
  with pages, routes under `/<module id>`, no duplicate route (the `AdminKit` pages included), no
  reserved path, valid menu items and groups. The start service also fails when
  `IAdminAuthorization`, `IAdminAuditLog` or `IAdminContext` is replaced or the `AdminKit`
  policy is changed.
- Guide for module authors: `docs/modules.md`.
- Module API, part 2 (#7): user tabs and dashboard widgets. `AdminUserRef` (user type and user
  ID of an app user) and `IAdminModuleBuilder.AddUserTab<TComponent>(title, permission, userType,
  order)` and `AddDashboardWidget<TComponent>(title, permission, order)`. A tab or widget without
  its permission is not rendered at all; tabs also filter by user type. Order: order, title key,
  module order. The dashboard shows the widgets; the tab host for the user detail page creates
  only the selected tab. Each tab and widget renders in its own error boundary: an exception is
  logged with the module ID and shows a general error text in that part only; an
  `AdminForbiddenException` shows the access text of its reason instead (a step-up link for an
  MFA denial). Both filter again after a committed role change.
- Start checks for tabs and widgets: the permission is registered; the component is not
  abstract, not routable and registered once per slot; a tab has a `[Parameter] AdminUserRef
  User`; the user type matches `^[a-z][a-z0-9_]*$`; the title is not empty.
- Module API, part 3 (#7): actions on app users. `IAdminModuleBuilder.AddAction<TTarget>` with
  `AdminActionDefinition<TTarget>` (0.1 supports `AdminUserRef` targets only), `AdminActionScope`
  (row, bulk or both), `AdminActionContext<TTarget>` and `AdminActionResult` (success or failure,
  message, after state). The only input is an optional or required reason. The internal action
  bar shows the actions that the admin may run, asks for the confirmation and the reason, and shows
  the result or a bulk summary. The internal runner checks the action, the scope (a row-only
  action is refused in bulk), the user type, the reason and, for every target, the permission
  against the database; it refuses a selection of more than 100 users with a message; it audits
  every target with an attempted entry and a succeeded or failed entry from the result (a
  returned failure and an exception are both `failed`). A denial runs and writes nothing and shows
  the access text (a step-up link for an MFA denial). A closed circuit stops a bulk run after the
  current user. The same user twice in a selection runs once.
- Start checks for actions: the action ID rule (2 to 4 segments, at most 100 characters, the
  module ID first) and uniqueness; a title; `RunAsync`; a valid scope; an `AdminUserRef` target;
  a registered permission; a valid user type.

- Audit log, part 1 (#6): `IAdminAuditLog.WriteAsync`, `AdminAuditEntry`, `AdminAuditOutcome`
  and `[AdminAuditRedact]` in `AdminKit.Abstractions`. `IAdminAuditLog` is scoped; the entry joins
  the current `IAdminUnitOfWork` and commits or rolls back with the change. It throws outside a
  unit and for `Outcome = Attempted`. `before` and `after` are redacted (attribute, secret names,
  bytes, depth 8, 16 KB).
- Migration `Audit`: table `audit_entries` with `actor_kind` and `attempt_id`, and guard triggers:
  no `UPDATE`, no `TRUNCATE`, no `DELETE` of an entry younger than 90 days (a constant in the
  trigger), `occurred_at` and `id` set by the insert trigger (an ID given with
  `OVERRIDING SYSTEM VALUE` is replaced). Sign-in, account and command-line events
  now go to this table.
- The grant (`--grant-to`, `MigrationsGrantTo`) revokes `UPDATE`, `TRUNCATE`, `REFERENCES` and
  `TRIGGER` on `audit_entries` after the table grant, and rejects a superuser, a role with
  `CREATEROLE` and a member of the migration or owner role (they could disable the audit
  triggers). The minimum supported version is PostgreSQL 16.
- Start check of the runtime role on `audit_entries`: a missing table or no `INSERT` right stops
  the start; owner rights or an `UPDATE` right give a warning.
- Audit log, part 2 (#6): `IAdminAuditLog.WriteAroundAsync` for a call outside the AdminKit
  transaction: an `attempted` entry commits before the call, and a result entry with
  `attempt_id` after it. The overload with a result mapper (`Func<T, AdminAuditResult>`,
  `AdminAuditResult.Succeeded(...)` / `.Failed(...)`) records a returned failure as `failed` and
  takes `after` from the result; an exception or a cancel is `failed`.
- Audit retention: `AdminKitOptions.Audit.RetentionDays` (`AdminAuditOptions`; null keeps every
  entry, else 90 to 3,650). A hosted job deletes older entries in batches of 5,000, each with its
  own `audit.retention` entry in the same transaction; one instance runs at a time.
- Role changes, role assignments and the code-role sync now write their audit entries
  (`roles.*`, `admins.roles.assign`) to `audit_entries`, in the unit of the change.
- Audit page (#6): `/audit`, menu entry "Audit log", permission `audit.read` (sensitive, needs an
  MFA session; granted to the built-in role Admin, not to Manager). Filters in the query string
  (time range in UTC, actor, module, action, target, outcome, correlation ID, IP or network),
  keyset paging on (`occurred_at`, `id`) with "Newer" and "Older", and a detail panel with the
  redacted `before` and `after` as text. An attempt without a result shows "pending", and after
  5 minutes "unknown". Reading the page is not audited; no export in 0.1. The writer now stores an
  IPv4-mapped client address (`::ffff:a.b.c.d`) as IPv4, and the IP filter also finds older rows
  in the mapped form.
- Permissions (#5): `IAdminAuthorization` (`HasPermissionAsync`, `EnsurePermissionAsync`),
  `AdminForbiddenException` with `AdminForbiddenReason`, `[AdminPermission("...")]` (policy and
  scheme `AdminKit`, so a host default policy is not combined in), `[AdminAnyAdmin]` and
  `AdminBuiltInRoles` in `AdminKit.Abstractions`; the `AdminAuthorizeView` component.
- Built-in permissions `roles.manage`, `admins.manage` and `settings.manage` (sensitive,
  SuperAdmin only). Permission names are public API.
- Permission registry with name rules, checked on start with the access rule of every admin page
  (exactly one of `[AdminPermission]`, `[AdminAnyAdmin]`, `[AllowAnonymous]`; the last two only on
  AdminKit pages).
- Migration `Roles`: tables `roles`, `role_permissions` and `admin_roles` (foreign keys to
  `roles` and `admins`), with the built-in roles SuperAdmin, Admin and Manager. A deactivated
  admin has no permissions. The migration gives the SuperAdmin role to every admin that has no
  role yet (before it, every admin counted as SuperAdmin). `create-superadmin` now writes the SuperAdmin role assignment, and
  only an active admin with that role counts as an existing SuperAdmin.
- Code roles (#5): `AdminKitOptions.AddRole(name, params permissions)`. The names and permissions
  are checked on start. The roles are synced after `admin-kit migrate`, after
  `ApplyMigrationsOnStart`, or else at the first permission check of the process, under an
  advisory lock. Until a sync works, code roles give no permissions. A role removed from code
  keeps its assignments but gives no permissions; a code role with the name of a custom role is
  not applied (error in the log, warning from `admin-kit migrate`). Migration `CodeRoleSync`
  (table `code_role_sync`): a sync from a process that started before the last writing sync does
  not write, so an old instance in a rolling deploy cannot restore its old roles. After a failed
  lazy sync, checks do not try again for 10 seconds; a check waits at most 2 seconds for a
  running sync.
- Role management services (#5): create, edit, delete and convert custom roles, and set the roles
  of an admin, with the escalation rules E1 to E11 checked in the unit of work against the
  database (only a SuperAdmin manages roles in 0.1; no caller grants a permission it lacks or
  changes a stronger role or admin; built-in and code roles are read-only; the names of declared
  code roles are reserved; an assigned role is not deleted). The last active SuperAdmin keeps the
  role, under a row lock. A change of an admin's roles renews the admin's security stamp, so the
  admin signs in again. Audit actions `roles.create`, `roles.update`, `roles.delete`,
  `roles.convert`, `roles.sync` and `admins.roles.assign`.
- Roles pages (#5): `{prefix}/roles` (list with the source of each role, the counts and warnings
  for a code role conflict and for roles removed from code), `{prefix}/roles/new` and
  `{prefix}/roles/{id}` (edit and delete a custom role; built-in and code roles are read-only; a
  role removed from code can be deleted or converted to custom). The permission picker is grouped
  by module and lists only the permissions that the admin may give. Rule errors show a text. Menu
  group "Administration" with the entry "Roles". Only a SuperAdmin with a two-factor session opens
  them in 0.1.
- One permission check for endpoints, the router, the menu, `AdminAuthorizeView` and services. A
  check inside a unit of work reads the database in its transaction; views use a cache of 10
  seconds that a role change clears after its commit.
- Access-denied page `{prefix}/access-denied`; the menu hides pages that the admin may not open; a
  denied action in a page shows a message, keeps the circuit and checks the page again (a missing
  two-factor step shows how to sign in again with it). After a committed role change, the menu,
  `AdminAuthorizeView` and the open page check again, so a page that is no longer allowed shows
  the access-denied content.
- Solution `AdminKit.slnx`: the `AdminKit` Razor Class Library (`net10.0`), unit tests (xUnit,
  bUnit), integration tests (`WebApplicationFactory`, Testcontainers PostgreSQL) and a sample host.
- Build rules: nullable, warnings as errors, `latest-recommended` analyzers, all security rules as
  errors, NuGetAudit, deterministic build, Source Link, package validation, public API tracking
  with `Microsoft.CodeAnalysis.PublicApiAnalyzers`.
- CI: `lint`, `test`, `content-check` and `security` (gitleaks and vulnerable packages).
- Release workflow: a `v*` tag on `main` runs the checks and tests, then publishes to nuget.org
  with trusted publishing after the approval of the `nuget` environment.
- Local gate `scripts/check.sh` and `docker-compose.yml` with PostgreSQL.
- Architecture document (`docs/architecture.md`) and ADRs 0001–0010.
- `AdminKit.Abstractions` package: `IAdminContext`, `AdminActor`, `AdminActorKind` and
  `IAdminUnitOfWork`. It references only the ASP.NET Core shared framework.
- `services.AddAdminKit(o => ...)` with `AdminKitOptions`: `UseNpgsql`,
  `MigrationsConnectionString`, `ApplyMigrationsOnStart` and `MigrationsGrantTo`. The options are
  checked when the host starts; a second `AddAdminKit` call throws.
- Admin database: schema `admin`, history table `admin.__migrations_history`, first migration
  with table `settings`. The admin uses its own connection pool, not the host's data source.
- `IAdminUnitOfWork`: one connection and one transaction for the AdminKit contexts in a unit.
- `app.RunAdminKitCommandsAsync(args)` with `admin-kit migrate [--grant-to <role>]`, run from the
  host's own executable. Exit codes 0, 1 and 2. The role name is checked (`public` and `pg_*`
  are rejected, the role must exist) and is never part of the SQL text. Grants are serialized
  with an advisory lock, and the runtime role gets no rights on `admin.__migrations_history`.
  A grant to the migration role or to the owner of schema `admin` is rejected.
- `ApplyMigrationsOnStart`: migrations before the server accepts requests, with an optional grant
  to the runtime role (`MigrationsGrantTo`).
- `app.MapAdminKit(prefix = "/admin")`: the admin in its own pipeline branch with its own route
  table. A host catch-all or fallback endpoint does not take admin paths. It throws when
  `AddAdminKit` was not called, when it is called twice, when the prefix is not valid, or after the
  host's `UseAuthorization()`; `AddAdminKit` without `MapAdminKit` stops the start. An anonymous
  guard endpoint `{prefix}/{**path}` (not in the OpenAPI document) keeps the implicit host
  authorization of `WebApplication` from blocking the admin. A host that calls `UsePathBase` must
  call `UseAuthentication()` and `UseAuthorization()` itself, after `MapAdminKit`.
- Cookie scheme and policy `AdminKit`: cookie `__Secure-AdminKit` (`HttpOnly`, `Secure`,
  `SameSite=Strict`, path `{host PathBase}{prefix}`), every admin page and the Blazor hub require
  the policy, and the login redirect goes to `{prefix}/login` (the login page comes with sign-in).
  A JWT or a host cookie never opens the admin, and the admin cookie is never a host user (it is
  valid only under the prefix). Under the prefix only `blazor.web.js` and the AdminKit static files
  are anonymous; other host files there need the admin cookie. A host with one scheme and no default keeps that
  scheme as its default; a host with no scheme of its own gets `AdminKit` as its implicit default.
- `IAdminContext` for admin requests and circuits (actor, IP, correlation ID), independent of the
  host's `AuthenticationStateProvider`.
- The admin shell in `AdminKit.Shell` (MudBlazor): root, router, layout with app bar and menu
  drawer, an error boundary, a reconnect message, the dashboard (empty state and the package
  version) and a 404 page inside the shell. The menu comes from an internal registry; it has one
  entry, Dashboard. The shell components are public only because a `.razor` component cannot be
  internal; they are not a contract. The MudBlazor static files under the prefix are anonymous.
- `AdminPage`: the first wrapper component (`AdminKit.Components`), with `Title`, `Actions` and
  `ChildContent`. No parameter has a MudBlazor type.
- Every shell string is in `Resources/AdminKitStrings.resx` (English). A host `ResourcesPath` or
  request culture does not change the lookup.
- The sample host calls `AddAdminKit`, `MapAdminKit` and `RunAdminKitCommandsAsync`; its root
  redirects to the admin.
- Admin accounts (migration `Admins`): tables `admins`, `admin_recovery_codes`,
  `admin_invitations`, `admin_tokens` and `data_protection_keys` in schema `admin`.
- Passwords: the Identity password hasher with own options (PBKDF2-HMAC-SHA512, 210,000
  iterations, NFC-normalized input, rehash of older hashes at sign-in) and a password policy
  (minimum length, maximum 128, not the email or the display name, not a common password).
- Lockout with an atomic attempt reservation before every password, TOTP and recovery code
  check; one counter for all three. TOTP (RFC 6238) with replay protection by time step,
  single-use hashed recovery codes, TOTP secrets encrypted with Data Protection.
- Options: `Mfa` (`AdminMfaPolicy`), `TotpIssuer` (required), `Session`, `SignIn`, `Password`,
  `Invitations` and `AllowUnpersistedDataProtectionKeys`, with range checks at start.
- Start check: outside Development, the host does not start when the Data Protection keys are
  not persisted (opt-out `AllowUnpersistedDataProtectionKeys`); Azure App Service storage is
  detected.
- Commands `admin-kit create-superadmin`, `setup-token`, `unlock`, `reset-mfa` and
  `reset-password`. A password comes from an environment variable or standard input, never
  from an argument.
- Sign-in pages (static server-rendered forms with antiforgery tokens): `login`, `login/mfa`,
  `login/recovery`, `login/enroll` (QR code as inline SVG, then 10 recovery codes shown once)
  and `logout` (a POST; a GET never signs out). Sign-out renews the security stamp, so every
  other session of the admin (other tabs, circuits and devices) ends at its next stamp check. A
  new enrollment always shows a new key. Between the password step and the MFA step the
  browser holds only the pending cookie `__Secure-AdminKit.Pending` (10 minutes) with a
  single-use nonce that is stored as a hash on the admin row. The return URL stays under the
  admin path.
- Admin session: a browser session cookie with a sliding idle limit
  (`Session.IdleTimeout`) and an absolute limit from the sign-in time
  (`Session.AbsoluteTimeout`), claims `amr` (`pwd`, `mfa`) and the security stamp. The stamp
  and the active state are checked once per `Session.SecurityStampValidationInterval`, in
  requests and in open circuits. With `Mfa = Required` a session without `mfa` ends.
- Interactive pages: an unused circuit signs out at the idle limit, and the endpoint
  `{prefix}/_session/keepalive` renews the cookie after user input (within the absolute limit).
  It renews only with the header `X-AdminKit-Session: keepalive` and a same-origin
  `Sec-Fetch-Site`; else it gives 400.
- `IAdminContext.IsMfaSession` is true for a session with the `amr` value `mfa`.
- The admin hub refuses a request from another origin (403): a WebSocket upgrade and a non-GET
  request need the own `Origin`; a GET without `Origin` is refused only with a cross-origin
  `Sec-Fetch-Site`. Behind a proxy that ends TLS, configure forwarded headers so the request
  scheme is `https`.
- Requests to the hub, to the keep-alive endpoint and every non-GET request without a valid
  session get 401 (403 for access denied) instead of a redirect to the login page.
- Sign-in form posts are limited per client address (`SignIn.RateLimitPerMinute`, a /64 for
  IPv6): over the limit gives 429 with `Retry-After`.
- Package dependency `Net.Codecrete.QrCodeGenerator` 3.2.1 (ADR-0008).
- Security headers on admin responses: a Content Security Policy with a nonce per request on
  every script (`script-src 'nonce-...' 'strict-dynamic' 'self'`, `style-src 'self'
  'unsafe-inline'` for MudBlazor, `frame-ancestors 'none'`), `X-Content-Type-Options: nosniff`,
  `Referrer-Policy: no-referrer`, and on pages `X-Frame-Options: DENY`,
  `Cache-Control: no-store` and `Permissions-Policy`. A host CSP stays next to the admin one. A
  host header middleware before `MapAdminKit` that writes in its own `OnStarting` callback cannot
  replace the admin CSP, `X-Frame-Options` or page `Cache-Control`; host header middleware should
  still skip the admin prefix.
- `AdminKitOptions.Hsts` (default true): `Strict-Transport-Security: max-age=31536000` on HTTPS
  admin responses, not on `localhost`, `127.0.0.1` or `::1`, without `includeSubDomains`, and
  never in place of a header that the host set (for example with `UseHsts`).
- `AdminKitOptions.RequireHost(...)` and `AllowNetworks(...)`: an admin request with another
  host name, or from a client address outside the networks, gets 404 before authentication. A
  network that is not valid stops the start. With `AllowNetworks`, a start warning when the
  forwarded headers options trust `X-Forwarded-For` from every source.
  When AdminKit is the host's only scheme, a refused request gets no session check and no
  cookie renewal.
- `AdminKitOptions.StoreDataProtectionKeysInAdminSchema()`: the application's Data Protection key
  ring in `admin.data_protection_keys`. A start warning when the keys have no encryption at rest
  (`ProtectKeysWith...`); together with a host `PersistKeysTo...` the start fails.
- Admin requests that `Sec-Fetch-Site` marks as from another origin get 403, except top-level
  navigations (GET or HEAD, `navigate`, `document`). So a same-site page on another origin, which
  gets the `SameSite=Strict` cookie, cannot use an admin session in the background.

[Unreleased]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v2.1.0...HEAD
[2.1.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v2.0.1...v2.1.0
[2.0.1]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v2.0.0...v2.0.1
[2.0.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v1.2.1...v2.0.0
[1.2.1]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v1.2.0...v1.2.1
[1.2.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.6.0...v1.0.0
[0.6.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.5.2...v0.6.0
[0.5.2]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.2.2...v0.3.0
[0.2.2]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.2.1...v0.2.2
[0.2.1]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/YuraBerez/admin-kit-dotnet/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/YuraBerez/admin-kit-dotnet/releases/tag/v0.1.0
