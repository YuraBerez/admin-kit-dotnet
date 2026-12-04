# ADR-0002: Blazor Interactive Server with MudBlazor behind wrapper components

Status: ACCEPTED
Date: 2026-12-04

## Context

The admin UI ships inside a NuGet package. It must build with the .NET SDK only, call host
services directly, and let modules add pages in C#.

## Options

1. **JavaScript SPA** (for example React) plus a JSON API. Needs a Node build in the package, and
   every module needs an API and front-end code.
2. **Razor Pages or MVC**. No build tools, but rich grids and dialogs need custom JavaScript.
3. **Blazor WebAssembly**. Needs an API for every operation; a large download; code runs in the
   browser.
4. **Blazor Interactive Server**. Components run on the server and call services directly. UI
   events travel over a SignalR circuit.

Component library: MudBlazor, Radzen, Fluent UI Blazor, or own components.

## Decision

Blazor Interactive Server (option 4) with MudBlazor (MIT, mature, no JavaScript build). Modules
and built-in pages use a small set of AdminKit wrapper components (page, table, form, dialog,
action button with a permission). No public AdminKit signature exposes a MudBlazor type.

## Consequences

- Pages call host services with no extra API layer. Data stays on the server.
- Each open tab holds a circuit and server memory. More than one instance needs sticky sessions
  (or a SignalR service) for the admin path.
- Long-lived circuits can keep stale access. Permissions are checked at action time, and the
  circuit revalidates the security stamp (ADR-0004, ADR-0005).
- MudBlazor can be replaced in a major version without a change to modules that use only
  wrapper components. A module that uses MudBlazor directly takes that risk itself.
- The MudBlazor version is pinned by AdminKit. A host that also uses MudBlazor must use a
  compatible version.
- Blazor and MudBlazor set inline styles, so the CSP needs `style-src 'unsafe-inline'`. Scripts
  stay nonce-only. XSS protection for styles rests on Razor encoding.
- Sign-in pages are static SSR forms with plain inputs, because a cookie sign-in cannot run in a
  circuit (ADR-0004).
