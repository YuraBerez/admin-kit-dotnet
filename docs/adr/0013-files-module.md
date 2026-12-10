# 0013. Files module: a storage port with local, Azure Blob and S3 stores

- Status: ACCEPTED
- Date: 2026-12-10

## Context

Admins need to upload static files (images, documents) and copy a permanent public URL (#88).
The files must live outside the database and work with local disk, Azure Blob Storage and
S3-compatible services (AWS S3, Cloudflare R2, MinIO). The module must work with every database
that #87 adds, so it must not use the database. Public files from a shared origin are a
security risk (stored XSS, MIME sniffing, public listing).

## Options

1. One package with all stores. Every host gets the Azure and AWS SDKs.
2. A module package with a storage port and the local store, and one package for each cloud
   (`AdminKit.Files.AzureBlob`, `AdminKit.Files.S3`). A host adds only the SDK it uses.
3. Store the bytes in the database. Simple, but it grows the admin database and needs a
   migration for each provider.

## Decision

Option 2.

- `AdminKit.Files` holds the module, the public port `IAdminFileStore` (five members, create-only
  `PutAsync`, no overwrite, no rename), the local file system store and the public URL builder. The
  URL is `PublicBaseUrl` + path, built on read and never stored.
- The Files packages use no database. The audit goes through `IAdminAuditLog`
  (`WriteAroundAsync`).
- Safe by default: the extension and the first bytes must both match a fixed table; the browser
  content type is never used; HTML, SVG, XML, script and executable types are denied and cannot be
  enabled; names are normalized to ASCII; paths are validated by one value type in the service and
  again in each store.
- Dependencies (amends [ADR-0008](0008-dependency-policy.md)): `AdminKit.Files.AzureBlob` uses
  `Azure.Storage.Blobs`; `AdminKit.Files.S3` uses `AWSSDK.S3`. `AdminKit.Files` adds none. The
  exact versions are chosen and pinned in the code PR, after the ADR-0008 checks.
- The core gets one new `IAdminModuleBuilder` member for the image preview CSP (plan, section 7.1).

Details: [plan](../plans/files.md).

## Consequences

- A host pays only for the store it uses. The module works the same on every database.
- The port is a public extension point; a new member is a breaking change, so it stays small.
- The circuit carries the upload bytes, so the size limit is modest (default 25 MB, hard cap
  100 MB). Larger files need a direct upload, which is a later decision.
- Every file is public. There are no private files or signed URLs in v1.
- Safe serving of the files is partly the host's job (separate origin, `nosniff` on the CDN). The
  docs say so.
