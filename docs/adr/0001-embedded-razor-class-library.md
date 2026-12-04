# 0001. The admin is embedded in the host as a Razor Class Library

- Status: ACCEPTED
- Date: 2026-12-04

## Context

A backend team needs an admin for its users, access and data. The admin must use the host's
users, rules and database, and must be cheap to add and to run.

## Options

1. **Separate admin service** that connects to the same database. It must copy the host's domain
   rules or call a private host API. It is one more deployment.
2. **Hosted admin (SaaS)** that reads the database or an API. Data leaves the host, and the host
   depends on a vendor.
3. **Template or code generator** that copies admin source into the host. Upgrades become manual
   merges.
4. **Embedded package**: a Razor Class Library that runs in the host process. The host adds it
   with `services.AddAdminKit(...)` and `app.MapAdminKit("/admin")`.

## Decision

Option 4. AdminKit is a set of NuGet packages. The core package is a Razor Class Library with the
UI, static assets, services and migrations. `MapAdminKit(prefix)` maps the admin in its own
pipeline branch, so its middleware applies only under the prefix. The host's data is reached only
through contracts that the host implements (ADR-0006, ADR-0007).

## Consequences

- No extra service to deploy. The admin uses the host's DI, configuration, logging and database.
- Upgrades are a package update and a migration step.
- The admin shares the process, the port and the host name with the public API. The security
  model must handle this (see the threat list in `docs/architecture.md`). A host can limit the
  admin to a host name or an IP allowlist.
- The admin scales with the host. Blazor Server needs sticky sessions with more than one
  instance (ADR-0002).
- AdminKit depends on the host's framework version: `net10.0` only.
