# Documentation

| Document | What it contains |
|---|---|
| [getting-started.md](getting-started.md) | Install, register, migrate, first SuperAdmin, first data, security notes |
| [api-audit-1x.md](api-audit-1x.md) | The public API of 1.x by group: keep, deprecate in 1.x, remove or make internal in 2.0 |
| [upgrade-to-1.0.md](upgrade-to-1.0.md) | Upgrade a host from 0.x to 1.x: each breaking change with its edit, migrations, StoreBilling 1.1 |
| [upgrade-2.0.md](upgrade-2.0.md) | Upgrade a host from 1.x to 2.0: each breaking change with its edit, and the new `AdminKit.Mcp` package (skeleton until the 2.0.0 release) |
| [demo.md](demo.md) | The demo host: run it with seeded data and a demo admin |
| [architecture.md](architecture.md) | Goals, packages, runtime, auth flow, data model, module API, security model, testing |
| [modules.md](modules.md) | Guide for module authors: rules, trust model, version policy |
| [entities.md](entities.md) | Host guide of entities from your own EF Core `DbContext`: list, filters, detail page, sensitive members |
| [identity.md](identity.md) | Guide for app users in ASP.NET Core Identity (`AdminKit.Identity`) |
| [store-billing.md](store-billing.md) | Host guide of the subscriptions module `AdminKit.StoreBilling` |
| [files.md](files.md) | Host guide of the files module `AdminKit.Files` |
| [feature-flags.md](feature-flags.md) | Host guide of the feature flags module `AdminKit.FeatureFlags` |
| [quiz.md](quiz.md) | Host guide of the quiz module `AdminKit.Quiz`: published read model, answers intake, host port, endpoints |
| [challenges.md](challenges.md) | Host guide of the challenges module `AdminKit.Challenges`: programs, days, publish, published read model |
| [mcp.md](mcp.md) | Host guide of the MCP server `AdminKit.Mcp`: setup, opt-ins, tokens (read only, MFA window), client configuration, tools, limits, audit, prompt-injection posture, a host MCP server in the same process, SDK versions |
| [performance-1x.md](performance-1x.md) | Measured numbers with large data, recommended host indexes, settings for large tables |
| [ui-kit.md](ui-kit.md) | Shared UI for module pages: buttons, confirm dialog, toast, state view |
| [dashboard.md](dashboard.md) | The dashboard: configure the built-in widgets, add your own widget, use the stat tile and the trend chart |
| [security-review-1x.md](security-review-1x.md) | The 1.x security review against OWASP ASVS 5.0: uploads, CSV export, masking, CSP, StoreBilling |
| [adr/](adr/README.md) | Architecture decision records |
| [plans/](plans/) | Implementation plans before code (plan review) |
