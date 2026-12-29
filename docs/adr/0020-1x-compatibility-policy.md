# 0020. Compatibility policy of 1.x

- Status: ACCEPTED. Applies to 1.x; carried over to 2.x by [ADR-0025](0025-2.0-release-scope.md)
- Date: 2026-12-14

## Context

ADR-0009 allows a minor version before 1.0 to break the API. Release 0.6.0 used that right four
times:

- A new required member on a public interface (`IAdminModuleBuilder.AddKeyedDashboardWidget`).
- A module ID that became reserved (`system`) after hosts could already use it. Other IDs became
  reserved in earlier releases, one at a time.
- A higher lower bound of a dependency range (`StoreBilling.Entitlements` 1.1.0, ADR-0008).
- A schema change that needs host action (a SQLite value converter).

After 1.0 a host must be able to update a minor or patch version with no code change. This ADR
states what 1.x promises, so that a reviewer can reject a change that breaks the promise.

## Options

1. **Keep ADR-0009 as it is.** SemVer and the `PublicAPI` files only. A new interface member is
   visible in the diff but is not forbidden.
2. **Freeze everything in 1.x.** Safe, but AdminKit cannot grow.
3. **A written policy per contract**: public API, schema, dependencies, deprecation and reserved
   IDs. Growth is allowed when it only adds.

## Decision

Option 3. SemVer applies from 1.0.0. All packages keep the same version (ADR-0009). A breaking
change needs a new major version. ADR-0009 stays valid; its rule "a minor version may break the
API before 1.0" ends at 1.0.0.

### Public API

A change in 1.x only adds. These changes are breaking:

- A new required member on an existing public interface or abstract class.
- A removed or renamed public type or member, or a changed signature (type, nullability, parameter
  order, default value).
- A new required parameter. Add an overload, or an optional parameter on a new overload.
- A changed behavior that a documented contract states.

A new capability uses one of these patterns:

1. **An optional interface.** The new members go on a new interface. AdminKit checks it at run
   time and uses a default when the host type does not implement it. `IAdminUserBlockStore` is the
   model: a user store that cannot block users does not implement it.
2. **A default interface method.** The new member of the existing interface has a default body.
   The default must be correct and safe: it does nothing, or it states "not supported". A
   default interface method needs a test of the default.
3. **A new overload or a new type.**

A change to a public interface has a test double in the unit tests that implements the interface
as it was in the last 1.x release. The build does not break on the new member.

A new member of an enum is breaking when a host `switch` can fail on it. The XML documentation of an
enum that can grow says "more values can be added", and AdminKit code that reads it has a default
branch.

### Schema

- A change in 1.x only adds: new tables, new nullable columns, new columns with a default value,
  new indexes.
- No rename, no drop, no type change and no narrower column before 2.0.0.
- A new column that a host must fill is breaking. A new non-null column has a default.
- Migrations stay forward-only (ADR-0009). A schema change ships in a minor version, never in a
  patch. A host that grants rights by hand gets the new tables listed in the CHANGELOG.
- A change that needs a step in the host (a value converter, a host migration) is breaking.
- All three provider packages (ADR-0012) get the same schema change in the same release.

### Dependencies

ADR-0008 sets the allowlist. For 1.x:

- A range is bounded by the major version: `[x.y.z, (x+1).0.0)`. Provider and EF Core packages stay
  on one major version (10 for 1.x).
- The lower bound can rise only in a minor release. A patch release never raises it.
- A rise needs a reason (a security advisory, or an API that AdminKit needs), an amendment to
  ADR-0008, a CHANGELOG entry under `### Changed` with the text "Requires X y.z or later", and the
  first sentence of the upgrade notes. The unit tests restore the lowest version of the range.
- A rise that makes a host choose between a vulnerable version and a source change is a security
  fix. It can ship in a patch release when the CHANGELOG says so.
- A new major version of a dependency is a new major version of AdminKit, unless the dependency
  API that AdminKit uses does not change.
- A new package dependency still needs an ADR (ADR-0008).

### Deprecation

- A member is first marked `[Obsolete("Use X. Removed in 2.0.")]` with a replacement. The warning
  is not an error in 1.x.
- A deprecated member stays for at least one minor release before it is removed. A removal is
  possible only in the next major release.
- The CHANGELOG lists the deprecation under `### Deprecated` in the release that adds it, and the
  removal under `### Breaking` of the major release.
- A deprecated member still works, and it keeps its tests.
- A schema element is deprecated in the docs, not removed (see Schema).

### Reserved IDs

Module IDs, permission names and widget IDs (ADR-0005, ADR-0006, ADR-0016) are public API. The
start of the host fails with a clear message when a host module uses a reserved ID.

- Reserved module IDs are the IDs of the built-in modules and of the routes of the admin. The
  full list is fixed in 1.0.0 and is in [docs/modules.md](../modules.md). In 1.x the list does not
  grow with single names. The 0.6.0 way (`system`, added alone) is not allowed.
- AdminKit also reserves the prefix `adminkit` for module IDs: an ID that equals `adminkit` or
  starts with `adminkit_`. A built-in module that 1.x adds takes an ID in this prefix, so a host
  module cannot conflict with it.
- The first segment of a permission name is the module ID. The segment `adminkit` and the segments
  of reserved IDs belong to AdminKit. A host module cannot declare a permission in them.
- A widget ID is `<module>.<key>` (ADR-0016). A host module cannot add a widget under a
  reserved module ID. A built-in widget key never changes or goes away in 1.x.
- A host that used a name before it became reserved was already broken by a reservation. The
  prefix rule exists so that this does not happen again after 1.0.
- A permission name, a module ID and a widget ID that AdminKit ships are never renamed in 1.x
  (ADR-0005).

### Not public API

As in ADR-0009: markup, CSS, page layout, MudBlazor types, internal types, and the exact text of
log and UI messages.

### Review rule

A pull request that changes a public interface, the schema, a dependency range or a reserved ID
states in its description which rule of this ADR it follows. `CONTRIBUTING.md` links this ADR in
the public API section.

## Consequences

- A host on 1.x updates every minor and patch version with no source change. A host that needs
  more than "update the package and apply the migrations" is a defect of AdminKit.
- Some designs are harder. A new member of a store needs an optional interface, so the code has
  one more run-time check.
- The default-method and optional-interface patterns need tests for the case "the host type does
  not have the new member".
- Breaking changes collect for 2.0.0. `[Obsolete]` and the CHANGELOG track them.
- The reserved prefix and the fixed list need a start-up check and a test, as the reserved-id
  issue plans. This ADR states the rule only.
- ADR-0008 and ADR-0009 stay as written. Where they differ for 1.x, this ADR wins.
