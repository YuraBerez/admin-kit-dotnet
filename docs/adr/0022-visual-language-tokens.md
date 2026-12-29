# 0022. Visual language: one generated token layer

- Status: ACCEPTED
- Date: 2026-12-29

## Context

The look of the admin came from three places that did not agree. The colours were defined twice:
in `AdminTheme` (the MudBlazor palette of the shell) and as `--adminkit-*` variables in
`adminkit.css` (the static sign-in pages). The stylesheet had six spacing tokens that 34 rules used,
while 116 rules wrote raw `rem` values. It had eight radius values and eleven font sizes, some of
them used once. It had no shadow scale and no shared focus ring: nine rules each wrote their own
`outline`. A change of one colour meant edits in two languages, and nothing checked the contrast.

The design refresh (components, density, theme switch) needs one base to build on, and ADR-0020
allows visual changes in 1.x: markup and CSS are not public API.

## Options

1. **Keep two sources and sync them by hand.** No work now; the drift comes back.
2. **Move the colours to CSS only.** MudBlazor needs its palette as C# (`MudTheme`), so the palette
   would be a second copy again.
3. **C# is the one source; the CSS tokens are generated from it.** `AdminTheme` holds the colours
   and renders a `<style>` element with the `--adminkit-*` custom properties. The stylesheet only
   reads tokens.

## Decision

Option 3.

- `AdminTheme` holds one palette for light mode and one for dark mode. The MudBlazor theme and the
  CSS tokens both read these values. The brand colour (`AdminKitOptions.PrimaryColor`) is the only
  host input, as before.
- `AdminTheme.TokenStyle` renders `:root{...}` with the light values,
  `@media (prefers-color-scheme: dark){:root:not([data-theme="light"]){...}}` and
  `:root[data-theme="dark"]{...}` with the dark values. The first block is the automatic case (the
  system setting); the attribute `data-theme` on `<html>` is the choice of the theme switch
  (`AdminKitOptions.ShowThemeSwitch`, default `true`; `adminkit-theme.js` keeps it in
  `localStorage` and sets it before the first paint). The shell layout and the
  sign-in layout both render it. The stylesheet no longer has default values.
- The token groups:
  - colour: `primary`, `primary-hover`, `on-primary`, `background`, `background-gray`, `surface`,
    `text`, `text-secondary`, `text-disabled`, `icon`, `border`, `border-hover`, `line`,
    `readonly`, `disabled`, `hover`, the status colours `danger`, `success`, `warning`, `info`, the
    text-on-tint pairs `error` and `notice` (with `*-background`), and `inverse-*`;
  - radius: `radius-sm` 4px, `radius-md` 8px, `radius-lg` 12px, `radius-pill`;
  - font size: `font-xs` 0.75rem, `font-sm`, `font-md` 0.875rem, `font-lg` 1rem, `font-xl`
    1.25rem, `font-2xl` 1.75rem;
  - shadow: `shadow-sm`, `shadow-md`, `shadow-lg`. One rule: surfaces (cards, tables, the app bar,
    the sign-in card) are flat; only menus, popovers, the picker list and dialogs are raised, with
    `shadow-lg`;
  - focus: `focus-ring` (`2px solid` in the brand colour) and `focus-offset`.
- The spacing tokens (`--adminkit-space-*`) stay in the stylesheet, because they do not depend on
  the colour mode. They are the next step of the refresh.
- `adminkit.css` has no colour literal, no `--mud-palette-*` reference and no radius or font size
  outside the scales. Unit tests enforce this and check that each `var(--adminkit-*)` has a
  definition.
- A unit test checks the contrast of every pair of tokens that the CSS puts together, in light and
  dark mode and for several brand colours: 4.5:1 for text, 3:1 for control borders, icons, status
  colours and the focus ring (WCAG 1.4.3 and 1.4.11). Decorative lines (`line`) and disabled text
  are outside the rule.
- A one-off radius or font size moves to the nearest step (for example 6px and 10px to 8px and
  12px). This is the only visual change of the token step.

## Consequences

- One edit in `AdminTheme` changes a colour in the shell and on the sign-in pages.
- A new component reads tokens only. A reviewer rejects a colour literal in `adminkit.css`.
- The tokens are `:root` custom properties, so a host can override one with its own CSS, but the
  generated `<style>` element comes later in the page than the stylesheet link: the host rule needs
  equal or higher specificity. A host that overrode `.adminkit-signin` variables keeps working,
  because that selector is more specific than `:root`.
- A host layout that shows AdminKit components without one of the two AdminKit layouts must render
  `TokenStyle` itself; there is no such supported setup today.
