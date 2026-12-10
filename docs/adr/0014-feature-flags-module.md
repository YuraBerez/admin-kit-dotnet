# 0014. Feature flags module: declared keys, an override table and a polling configuration source

- Status: ACCEPTED
- Date: 2026-12-10

## Context

A host keeps its feature flags and small remote config values in the configuration files. A change
needs a deploy. Admins want to change them from the admin, with no restart, on every replica and
in other processes (a worker) that read the same database (#95). The change must be safe: no
free-form keys, no secrets, a type check, rules from the host, an audit entry and an MFA session.
AdminKit supports PostgreSQL, SQL Server and SQLite (ADR-0012), so the design must work on all
three with no new dependency.

## Options

1. **Where the overrides live.**
   a. A new table in the core `AdminKitDbContext`, with one migration in each provider package.
   b. The existing `settings` table, with a key prefix. No migration, but no value type, no
   concurrency version and no reason.
   c. A module `DbContext` with its own migrations. It needs one more provider package for each
   database (three packages).
2. **How other processes see a change.**
   a. Each process polls the table and raises the configuration reload token on a change.
   b. A push channel (`LISTEN/NOTIFY`, a message bus). It differs for each database or needs a
   new dependency.
3. **How the values reach host code.**
   a. A configuration source (the last one), so `IConfiguration`, `IOptionsMonitor<T>` and
   `IOptionsSnapshot<T>` see the values with no code change. `IOptions<T>` gets an opt-in
   registration that reads the monitor.
   b. A typed flag service that host code calls. Every consumer must change.

## Decision

1a, 2a and 3a.

- New package `AdminKit.FeatureFlags`. It is a friend assembly of `AdminKit` with an exact
  version dependency, as the provider packages (ADR-0012). The table `feature_flag_overrides`
  is in the core model; each provider package has its migration.
- The host declares every key in code, with its type (bool, string, integer, number, JSON), its
  description and its limits. Only declared keys can change, and the configuration source
  holds only declared keys. A secret-like key name stops the start.
- A hosted poller reads the table at start and then every `ReloadInterval` (default 30 seconds,
  5 seconds to 10 minutes). It sets the data of the configuration source and raises the reload
  token only on a change. It applies every declared check again, so a row that is out of range
  is ignored. A read error keeps the last data. The bound: a committed change applies in every
  process that can read the database within `ReloadInterval` plus a read budget of 5 seconds
  (pool wait, connection open and query). The admin's own process applies it at once.
- `AddLiveOptions<T>()` registers `IOptions<T>` as the current value of `IOptionsMonitor<T>`.
- A worker uses `AddAdminKitFeatureFlagReader` (data access, source and poller only).
- Optional dynamic keys (owner decision): an admin creates a typed key at runtime, only under a
  fixed prefix (default `RemoteConfig`). It can never set a key outside the prefix, and never
  shadow a declared key or a configuration key; a deploy value always wins. The row stores its
  schema. Opt-in, with a key count and a size quota.
- A write reads the table fresh, runs the rules and the options checks on that state, and then,
  under a transaction lock, checks that no row version changed since that read (else a conflict).
  So two admins cannot pass a rule together on old values.
- Each set and reset writes its audit entry in the same unit of work as the row. Permissions:
  `flags.view` and `flags.manage` (sensitive, no built-in role).
- Host rules (`IAdminFeatureFlagRule`) give errors that refuse a change and warnings that need a
  confirmation.
- An optional client endpoint gives the values that the host marks public. It requires
  authorization by default.

Details: [plan](../plans/feature-flags.md).

## Consequences

- Each host gets one more table in the AdminKit schema, also when it does not use the package.
- The package must have the same version as the core.
- Replicas can show different values for up to the bound. A flag must be safe in both states for
  that time. A process that cannot read the database keeps its last values.
- A value that decides a service registration at start does not change live. The guide says so.
- JSON values are one string at the key, not child keys. A host reads them with
  `JsonSerializer` or binds them to a string.
- The architecture rule "a client endpoint returns only data for the current app user" gets one
  exception: the public remote config values.

## Links

- Builds on [ADR-0003](0003-own-dbcontext-admin-schema.md), [ADR-0006](0006-module-api.md) and
  [ADR-0012](0012-database-provider-packages.md).
- Plan: [feature-flags](../plans/feature-flags.md)
