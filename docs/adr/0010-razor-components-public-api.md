# 0010. Public `.razor` components and the public API analyzers

- Status: ACCEPTED
- Date: 2026-12-04

## Context

ADR-0009 tracks the public API with `Microsoft.CodeAnalysis.PublicApiAnalyzers`. The wrapper
components (ADR-0002) are public, and they are easiest to write as `.razor` files. The Razor
generator emits code that the analyzers reject:

- RS0041 (public members use nullable-oblivious types): the generated `BuildRenderTree` override
  and other generated members are nullable-oblivious.
- RS0016 (symbol not in the public API files): every generated public member must be listed.

The project setup (#1) has an interim rule: public components are C# classes that derive from
`ComponentBase`, and there is no `_Imports.razor`. This ADR replaces that rule.

## Options

1. **C# classes only** for public components. Safe, but hard to write and read for markup.
2. **Disable the public API analyzers** in the Razor project. Loses the main protection of
   ADR-0009.
3. **Suppress RS0041 only, in the Razor project only.**

## Decision

Option 3. The Razor project (`src/AdminKit`) sets `<NoWarn>$(NoWarn);RS0041</NoWarn>` in its own
project file. No other project and no other rule is suppressed.

Reason: RS0041 warns about nullable-oblivious types in generated code. Hand-written code is
already covered: nullable is on and warnings are errors, so a nullable mistake in a component's
own members fails the build. RS0016 and RS0017 stay on, so every public symbol, including the
generated ones, is still tracked. The `PublicAPI` files keep the generated lines, for example
`~override AdminKit.Components.AdminTable<TItem>.BuildRenderTree(...) -> void` (the `~` marks an
oblivious signature).

`_Imports.razor` is not used, because the Razor compiler generates a public `_Imports` type for
it, and that type would become public API. C# `global using` lines do not replace it for markup:
they apply to C# code in `@code`, but the Razor compiler finds the component for a tag (for
example `<MudTable>`) only through Razor `@using` directives. Without one, the tag compiles as a
plain HTML element with warning RZ10012, which is an error here. So every `.razor` file starts
with its own `@using` lines (for example `@using MudBlazor`), or uses the full tag name.

Check in #3: the first wrapper component uses a MudBlazor tag. The build (warnings as errors)
fails on RZ10012 if its `@using` is missing, and a bUnit test asserts that the rendered markup is
the MudBlazor component (for example the `mud-table` class), not a plain element.

## Consequences

- Public components can be `.razor` files. The C#-class rule in `AGENTS.md` and
  `CONTRIBUTING.md` is replaced by a link to this ADR.
- Any change to a public component's signature still shows in the `PublicAPI` diff.
- Each `.razor` file repeats its `@using` lines. This is a few lines per file, and the public API
  has no `_Imports` type.
- A nullable-oblivious member in hand-written C# in the Razor project is not caught by RS0041.
  The nullable compiler warnings (errors) still catch nullable mistakes in that code.

## Amendment (2026-12-05, #12)

The Razor page package `src/AdminKit.StoreBilling` also sets `<NoWarn>$(NoWarn);RS0041</NoWarn>`
in its own project file, for the same reason. Its pages are `.razor` components, and the Blazor
router finds pages only among the exported (public) types of an assembly, so a module page is
public even when it is not a contract. As in `src/AdminKit`, such a page has
`[EditorBrowsable(EditorBrowsableState.Never)]`, says "not a contract" in its comment, and keeps
its generated lines in the `PublicAPI` files (RS0016 and RS0017 stay on). No other project and no
other rule is suppressed.
