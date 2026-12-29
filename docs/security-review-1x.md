# Security review of AdminKit 1.x

Date: 2026-12-29. Standard: OWASP ASVS 5.0.0, levels 1 and 2. Scope of this part: file uploads
(`AdminKit.Files`), the CSV export ticket, the masking of sensitive entity members (also in logs
and the audit log), the Content Security Policy, and the StoreBilling revoke path and start check.

An earlier architecture review covered authentication, sessions, access control and CSRF. It found
no gap: a page without a permission stops the start, every endpoint is behind the admin policy,
each request checks `Sec-Fetch-*`, the hub origin, antiforgery and the rate limits, and a circuit
checks the session again every 30 seconds. This document does not repeat that work.

Each area has three parts: what passed (with the ASVS 5.0 section and the file), what this pull
request fixes, and what goes to a follow-up issue. The tables name the ASVS section; an item number
is given only where one requirement matches exactly.

## 1. File uploads (`AdminKit.Files`)

Verdict: **passed**. One low hardening item for the cloud stores goes to a follow-up issue.

| ASVS | Requirement | Result | Where |
|---|---|---|---|
| V5.2 | Only files of an allowed size | Passed. The size is counted while the bytes are copied to a temp file, not taken from the browser. Above `MaxFileSize` (hard limit 100 MB) the upload stops. The page also limits the size and the number of files. | `src/AdminKit.Files/FilesService.cs` (`SpoolAsync`), `src/AdminKit.Files/FilesSettings.cs`, `src/AdminKit.Files/Pages/FilesPage.razor` |
| V5.2 | The extension is allowed and the content matches it | Passed. The extension and the first 8 KB must both match one row of the type table (magic bytes; UTF-8 check for text, a JSON start for JSON). The browser content type is never used. HTML, SVG, XML, script and executable types and extensions are always denied, also when a host lists them. | `src/AdminKit.Files/ContentTypeRules.cs`, `FilesService.UploadAsync` |
| V5.2 | Compressed files | Passed. A zip is off by default. AdminKit never opens an archive. | `ContentTypeRules.DefaultMediaTypes` |
| V5.3 | Uploaded files are not run as server code | Passed. `UseAdminLocalFiles` serves only the supported extensions (`ServeUnknownFileTypes = false`) with `X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none'; sandbox`. Text, CSV, JSON and zip get `Content-Disposition: attachment`. | `src/AdminKit.Files/LocalFilesApplicationBuilderExtensions.cs` |
| V5.3 | A file path from user input cannot leave the store | Passed. The browser name becomes a safe segment (ASCII `a-z 0-9 -`, no device names). `AdminFilePath` allows only canonical paths (no `..`, `\`, `%`, `:`, control characters; at most 8 segments). The local store checks that the full path stays under the root and refuses links and reparse points; the file server does the same for each segment and never lists a directory. A dot segment (the temp folder) is 404. | `src/AdminKit.Files/NameNormalizer.cs`, `src/AdminKit.Files/Store/AdminFilePath.cs`, `src/AdminKit.Files/LocalFileStore.cs`, `src/AdminKit.Files/RegularFilesFileProvider.cs` |
| V5.3 | No overwrite of an existing file | Passed. A store write is create-only. A taken name gets `-2` to `-20`, then a random suffix. | `FilesService.PutWithFreeNameAsync` |
| V8.2, V8.3 | Access control on each operation | Passed. List needs `files.view`; upload and delete check `files.view` and their own permission in a database read at the time of the write. | `FilesService.EnsureWriteAsync` |
| V16.2, V16.3 | Audit of writes; no secret in logs | Passed. Upload, folder create and delete are audited (path, size, content type). A store failure log has the kind only, not a path or a credential. | `FilesService` (`AuditedAsync`, `LogStoreFailure`) |
| V12.1 | Public URLs use TLS | Passed. `PublicBaseUrl` must be an absolute `https` URL (`http` only for a loopback host). | `src/AdminKit.Files/FilesSettings.cs` |

Resolved ([#170](https://github.com/YuraBerez/admin-kit-dotnet/issues/170)): AdminKit makes no
pre-signed URL or SAS, so it has no response override to set. A PDF is now stored as an
attachment like the other risky types. `docs/files.md` has a section with the exact `nosniff` and
sandbox CSP headers and the CDN setup (CloudFront, Azure Front Door, Cloudflare).

## 2. CSV export ticket

Verdict: **passed**, with one small fix in this pull request and one low follow-up issue.

| ASVS | Requirement | Result | Where |
|---|---|---|---|
| V11.5 | A one-time token from a secure random source | Passed. 32 bytes from `RandomNumberGenerator`, base64url. | `src/AdminKit/Entities/AdminEntityExport.cs` (`AdminEntityExportTickets.Create`) |
| V7.2 | Short life and single use | Passed. A ticket lives 60 seconds. `Take` removes it before any other check, so a second request, or a request from another session, gets 404 and the ticket is gone. | `AdminEntityExportTickets.Take` |
| V8.2 | Scope | Passed. The ticket is bound to the entity key, the admin ID and the security stamp of the session. The endpoint is behind the admin policy, and `ExportAsync` checks `read`, `export` (two-factor session by default) and `delete` for deleted rows again in the database. | `AdminEntityExportEndpoint.HandleAsync`, `src/AdminKit/Entities/AdminEntityService.cs` (`EnsureExportAsync`) |
| V14.2 | No sensitive data in the URL | Passed. The ticket holds the query, so no filter value or search text is in the URL. The ticket itself is in the query string, but it works only once, only for its session and for 60 seconds. `Referrer-Policy: no-referrer` and `Cache-Control: no-store` apply. | `AdminEntityExportEndpoint`, `src/AdminKit/Security/AdminSecurityHeaders.cs` |
| V3.4, V3.2 | Correct content type, download | Passed. `text/csv; charset=utf-8`, `Content-Disposition: attachment`, `nosniff`. A failure after the first byte aborts the response, so the browser does not keep a cut file. | `AdminEntityExportEndpoint.HandleAsync` |
| V1.2.10 | CSV and formula injection | Passed after the fix below. RFC 4180 quoting; a text cell gets a `'` before a formula start at the start and after each `,` or `;`. Values that AdminKit formats itself (numbers, times) are not changed. | `AdminEntityCsv.Text`, `AdminEntityCsv.Cell` |
| V16.2 | Audit | Passed. The export is audited with the row count, the column keys and the filter keys, never a filter value or the search text. | `AdminEntityCsv.AuditShape` |

Fixed in this pull request:

- The formula start set now also has the null character (listed in ASVS 5.0 V1.2.10) and the
  full-width forms of `=`, `+`, `-` and `@` (U+FF1D, U+FF0B, U+FF0D, U+FF20), which some
  spreadsheet locales read as formula starts. Tests: `AdminEntityCsvTests`.

Resolved ([#171](https://github.com/YuraBerez/admin-kit-dotnet/issues/171)): one admin keeps at
most 5 live tickets, and a new ticket removes the oldest ticket of the same admin only. The limit
of 1,000 for the process stays as a backstop.

## 3. Masking of sensitive entity members

Verdict: **passed**, with one fix in this pull request.

| ASVS | Requirement | Result | Where |
|---|---|---|---|
| V14.2, V8.2 | Only the data that the user may see | Passed. A sensitive member is not read by the list query. The detail query reads it only for an admin with `entities.<key>.update`; for other admins the value is `***`. | `src/AdminKit/Entities/AdminEntityRuntime.cs` (`Project`, `Mask`), `src/AdminKit/Entities/AdminEntityService.cs` (`FindAsync`) |
| V14.2 | No oracle on the hidden value | Passed. A sensitive member cannot have search, sort or filter, and the title cannot read it. A computed member that reads it is sensitive too. The start stops otherwise (E9). | `src/AdminKit/Entities/AdminEntityCatalog.cs` (`CheckSensitivity`) |
| V14.2 | Export | Passed. The export columns leave out every sensitive member. | `src/AdminKit/Entities/AdminEntity.cs` (`ExportColumns`) |
| V16.2 | No sensitive data in the audit log | Passed. A write is audited with the changed field keys; `AuditValues()` adds values, but never for a sensitive member (start check). A delete stores the title only, and the title cannot read a sensitive member. Form messages are never audited. | `src/AdminKit/Entities/AdminEntityWrites.cs` (`AdminEntityAudit`) |
| V16.2 | No sensitive data in logs | Passed. The failure log has the entity key and the operation. EF Core puts parameter values in an exception only with `EnableSensitiveDataLogging`, and Npgsql puts row values in an error only with `Include Error Detail`, both host settings that must stay off in production. | `AdminEntityService` (`LogFailed`) |

Fixed in this pull request:

- The `display` and `search` expressions of a `Reference<T>` could read a sensitive member of the
  target entity. The display text shows on the list, on the detail page and in the CSV, and the
  picker searches it, so this was a path around the masking. The start now stops when the target
  is a registered entity and either expression reads one of its sensitive members (E9). Tests:
  `AdminEntityHandlerTests.E9_*`.

## 4. Content Security Policy

Verdict: **passed**. Every script has the per-request nonce; the inline style exception is
accepted.

The admin HTML responses get this policy (`src/AdminKit/Security/AdminSecurityHeaders.cs`):

```text
default-src 'self'; script-src 'nonce-<16 random bytes>' 'strict-dynamic' 'self';
style-src 'self' 'unsafe-inline'; img-src 'self' data: <module image origins>; connect-src 'self';
font-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'
```

| ASVS | Requirement | Result | Where |
|---|---|---|---|
| V3.4 | A CSP on every HTML response; scripts by nonce | Passed. The nonce is 16 random bytes per request, kept on the `HttpContext`, so the header and the tags agree also on the 404 page. The shell has no inline script: the four `<script>` tags load files and carry the nonce. `'strict-dynamic'` trusts only these scripts and what they load, so a script URL of the host origin without the nonce is refused. No `unsafe-eval`. | `AdminCspNonce`, `src/AdminKit/Shell/AdminApp.razor` |
| V3.4 | `object-src 'none'` and `base-uri` | Passed. | `AdminSecurityHeaders.ContentSecurityPolicy` |
| V3.4 | Framing | Passed. `frame-ancestors 'none'` and `X-Frame-Options: DENY` (locked, so a later host callback cannot weaken them). Blazor's own `frame-ancestors 'self'` is turned off. | `AdminSecurityHeaders.Apply`, `src/AdminKit/Hosting/AdminKitBranch.cs` |
| V3.4 | `nosniff`, `Referrer-Policy` | Passed. `nosniff`, `no-referrer`, `Permissions-Policy`, `Cache-Control: no-store` on pages. | `AdminSecurityHeaders.Apply` |
| V3.4 | A host policy does not weaken it | Passed. A host CSP stays next to the admin CSP; the browser applies both. | `AdminSecurityHeaders.Apply` |
| V1.2 | Raw HTML | Passed. `MarkupString` is used only for the theme style (computed `#RRGGBB` values; `PrimaryColor` is validated at start) and the TOTP QR code (SVG path data from the QR encoder). | `src/AdminKit/Shell/AdminTheme.cs`, `src/AdminKit/Auth/AdminEnrollment.cs` (`QrSvg`) |

Accepted risk (no issue):

- `style-src 'unsafe-inline'`: Blazor and MudBlazor set `style` attributes, and a nonce does not
  cover attributes. With `script-src` locked by nonce and `img-src`/`connect-src` limited, an
  injected style cannot run code or send data to a new origin.
- No `report-to` directive. AdminKit does not ask for violation reports.

## 5. StoreBilling revoke path and start check

Verdict: **fixed in this pull request** (admin-kit-dotnet#151).

- Revoke: the service read at most 10 pages of 100 manual grants of the subject to check the owner,
  and then called the revoke overload without a subject. A subject with more than 1,000 manual
  grants got a false "not found". Now the service finds the grant with
  `IEntitlementStore.FindManualGrantAsync(subject, id)` and revokes it with the subject-scoped
  `IEntitlementService.RevokeGrantAsync(subject, id, ...)`, so the write itself refuses a grant of
  another subject (ASVS V8.2, object-level access). StoreBilling marks the overload without a
  subject `[Obsolete]` for its 2.0. Tests: `SubscriptionServiceTests` (a grant past the old 1,000
  limit; a grant of another user stays active and the attempt is audited as `not_found`).
  Where: `src/AdminKit.StoreBilling/BillingService.Subscriptions.cs`.
- Start check B7: the start checked only that the StoreBilling services are registered. A host
  that forgot its migration failed later, in the subscriptions tab and the dashboard widgets. Now
  `BillingSchemaCheck` reads one empty page of the manual grants, the store grants and, when the
  store gives the statistics queries, the event history, after every hosted service has started
  (a migration in `IHostedService.StartAsync` runs first; one in `BackgroundService.ExecuteAsync`
  may not, because the start does not wait for it). A failed read LOGS an error that names the
  reason and the fix; it does not stop the host. Reason: stopping the host would break a host that
  migrates in `ExecuteAsync` and starts on 1.1.0 (1.x compatibility). The widgets already log the
  cause and show a fixed text. Tests: `SchemaCheckTests` and
  `BillingCatalogEditTests.B7_a_host_without_the_StoreBilling_tables_still_starts` (a forgotten
  migration and a migration in a `BackgroundService`).
  Where: `src/AdminKit.StoreBilling/BillingSchemaCheck.cs`.

## Summary

| Area | Verdict | Fixed here | Follow-up |
|---|---|---|---|
| File uploads | Passed | none | #170 (low, resolved) |
| CSV export ticket | Passed | Formula start set (null, full-width) | #171 (low, resolved) |
| Entity masking | Passed | Reference display or search of a sensitive member stops the start | none |
| CSP | Passed | none | none (inline styles accepted) |
| StoreBilling | Fixed | Subject-scoped revoke; B7 table check (logs, never stops the host) | none |

No high or medium finding is open.
