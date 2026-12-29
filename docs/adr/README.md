# Architecture decision records

One file per decision: `NNNN-short-title.md`, numbered in order. Copy
[template.md](template.md) to start a new record and add a row to the index.

| # | Title | Status |
|---|---|---|
| [0001](0001-embedded-razor-class-library.md) | The admin is embedded in the host as a Razor Class Library | ACCEPTED |
| [0002](0002-blazor-server-mudblazor.md) | Blazor Interactive Server with MudBlazor behind wrapper components | ACCEPTED |
| [0003](0003-own-dbcontext-admin-schema.md) | Own DbContext, migrations and schema `admin` in PostgreSQL | ACCEPTED (amended by 0012) |
| [0004](0004-separate-admin-auth-scheme.md) | Separate admin authentication scheme with MFA | ACCEPTED |
| [0005](0005-permission-based-rbac.md) | Permission-based authorization; roles are permission sets | ACCEPTED |
| [0006](0006-module-api.md) | One module API for built-in and third-party modules | ACCEPTED |
| [0007](0007-user-stores-per-type.md) | One `IAdminUserStore` per app user type | ACCEPTED |
| [0008](0008-dependency-policy.md) | Dependency policy | ACCEPTED |
| [0009](0009-public-api-tracking.md) | Public API tracking and versioning | ACCEPTED |
| [0010](0010-razor-components-public-api.md) | Public `.razor` components and the public API analyzers | ACCEPTED |
| [0011](0011-entity-crud-host-dbcontext.md) | Entity CRUD over the host DbContext with an optional write handler | ACCEPTED |
| [0012](0012-database-provider-packages.md) | Database provider packages with an internal dialect | ACCEPTED |
| [0013](0013-files-module.md) | Files module: a storage port with local, Azure Blob and S3 stores | ACCEPTED |
| [0014](0014-feature-flags-module.md) | Feature flags module: declared keys, an override table and a polling configuration source | ACCEPTED |
| [0015](0015-ui-kit-wrappers.md) | UI kit wrappers: confirm dialog, toast, state view and button | ACCEPTED |
| [0016](0016-dashboard-widgets.md) | Dashboard widgets: stable keys, host settings, building blocks | ACCEPTED |
| [0017](0017-dashboard-admin-layout.md) | Dashboard layout of one admin | ACCEPTED |
| [0018](0018-data-kit.md) | Data kit: server-paged table, pager and display parts | ACCEPTED |
| [0019](0019-entity-picker.md) | Entity picker, entity link, implicit references and the unsaved-changes guard | ACCEPTED |
| [0020](0020-1x-compatibility-policy.md) | Compatibility policy of 1.x | ACCEPTED. Applies to 1.x; carried over to 2.x by 0025 |
| [0021](0021-quiz-module.md) | Quiz module: steps, publish snapshots, anonymous answer sessions | ACCEPTED |
| [0022](0022-visual-language-tokens.md) | Visual language: one generated token layer | ACCEPTED |
| [0023](0023-challenges-module.md) | Challenges module: programs of days, localizable texts, publish snapshots | ACCEPTED |
| [0024](0024-mcp-server-package.md) | MCP server package: AI agents read and change admin data through the admin services | ACCEPTED |
| [0025](0025-2.0-release-scope.md) | 2.0 release scope and 1.x maintenance | ACCEPTED |
