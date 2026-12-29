# Implementation plan: Files module (#88)

> Historical plan; the current name is `AddFiles`. `AddAdminFiles` is deprecated in 1.x. See [api-audit-1x.md](../api-audit-1x.md).

- Issue: #88 (Files: upload static files and copy a permanent public URL).
- Status: round 3. Plan review of round 1 (c2574c1) gave four changes, all folded in (revision log).
  The owner accepted the recommended answers of Q1 to Q14 (section 17). PR 1 (core) is implemented;
  section 18 lists where the code differs from this plan.
- Fixed decisions: ADR-0006 (module API), ADR-0008 (a new dependency needs an ADR, see
  [ADR-0013](../adr/0013-files-module.md)), ADR-0009 and ADR-0010 (public API, public `.razor`).
- Builds on merged code only: `AdminKitBuilder.AddModule`, `IAdminModuleBuilder`,
  `IAdminAuthorization`, `IAdminAuditLog.WriteAroundAsync` with a result mapper, `AdminPage`.
- Relation to #87 (database provider packages): the Files packages use no database, no EF Core
  type and no `DbContext`. Files live only in the blob store. The audit goes through
  `IAdminAuditLog` (an `AdminKit.Abstractions` contract). So #87 and this work touch no common
  file, except the shared lists (section 15).

## 1. Scope

| In #88 | Notes |
|---|---|
| Package `AdminKit.Files`: module, storage port `IAdminFileStore`, local file system store, public URL builder | Sections 2, 3 |
| Package `AdminKit.Files.AzureBlob`: Azure Blob Storage store | Section 3.4 |
| Package `AdminKit.Files.S3`: S3-compatible store (AWS S3, Cloudflare R2, MinIO) | Section 3.5 |
| Folders (key prefixes), create an empty folder, delete an empty folder | Section 3.2 |
| Multi-file upload with drag and drop, progress, image preview, copy URL, delete with confirmation | Section 7 |
| Size limit, allowed content types with safe defaults, name normalization, collision handling | Sections 4, 5 |
| `Content-Type`, `Cache-Control` (and `Content-Disposition` for non-inline types) set on upload | Section 4.5 |
| Permissions `files.view`, `files.upload`, `files.delete`; audit of upload and delete | Sections 6, 8 |

| Not in #88 | Why |
|---|---|
| Rename, move, replace under the same URL | Out of scope (owner). A name is permanent once it is public |
| Search, tags | Out of scope |
| Signed or expiring URLs, private files | Out of scope. Every file is public. The UI says so |
| Image resize, thumbnails, video poster | No user. The list shows the original image, scaled by CSS, up to a size cap |
| Recursive folder delete | A mistake would remove many public URLs. Q4 |
| Uploads that bypass the circuit (a direct browser upload with a pre-signed URL) | Needs signed URLs and a client endpoint. Later, with its own plan |
| SVG | Active content. Denied in v1. Q3 |

## 2. Packages and dependencies

```text
src/AdminKit.Files/                Razor SDK; ProjectReference AdminKit
  AdminKit.Files.csproj
  AdminKitBuilderFilesExtensions.cs  public: AddAdminFiles(configure) -> AdminFilesBuilder
  AdminFilesBuilder.cs               public: UseLocalFileSystem(...); store packages add UseAzureBlob, UseS3
  AdminFilesOptions.cs               public options (section 4.1)
  IAdminFileStore.cs and data types  public: the storage port (section 3)
  AdminFilePath.cs                   public: validated path value (section 3.1)
  LocalFileStore.cs                  internal; options public (AdminLocalFilesOptions)
  LocalFilesApplicationBuilderExtensions.cs  public: UseAdminLocalFiles(requestPath) (section 9)
  FilesModule.cs                     internal IAdminModule (Id "files")
  FilesService.cs                    internal: the only path from the UI to the store
  UploadPipeline.cs, NameNormalizer.cs, ContentTypeRules.cs, PublicUrlBuilder.cs   internal
  Pages/ (FilesPage.razor, dialogs), Resources/, wwwroot/ (files.css, files.js)
  PublicAPI.Shipped.txt / PublicAPI.Unshipped.txt
src/AdminKit.Files.AzureBlob/      class library, no Razor. PackageReference Azure.Storage.Blobs;
                                   ProjectReference AdminKit.Files
src/AdminKit.Files.S3/             class library, no Razor. PackageReference AWSSDK.S3;
                                   ProjectReference AdminKit.Files
tests/AdminKit.Files.Tests/        unit, store contract (local, Azurite, MinIO) and bUnit tests
```

- **No database.** The Files projects reference `AdminKit` (for `AdminPage`, the module host and
  the audit service), as `AdminKit.StoreBilling` does. They never reference an EF Core package
  and never use `AdminKitDbContext`. Until #87 merges, `AdminKit` brings the Npgsql provider. After
  #87, the core has no database driver, so a SQL Server host gets no Npgsql through Files. A test
  in `tests/AdminKit.Files.Tests` checks that no Files assembly references `Microsoft.EntityFrameworkCore*`.
- **Store packages reference `AdminKit.Files`, not `AdminKit` directly.** They implement the
  public port. A host that uses Azure adds `AdminKit.Files.AzureBlob` and gets `AdminKit.Files`.
- **Version coupling.** All AdminKit packages have one version. After #87, the exact-version rule
  of its `Directory.Build.targets` (`[x.y.z]` on the project reference) applies to the three new
  packages too. Before #87 merges, the project references use the same range style as
  `AdminKit.StoreBilling`.
- **Dependencies (ADR-0013, amends ADR-0008).** `AdminKit.Files`: none beyond `AdminKit` and the
  shared framework. `AdminKit.Files.AzureBlob`: `Azure.Storage.Blobs` (MIT). `AdminKit.Files.S3`:
  `AWSSDK.S3` (Apache-2.0). Both are pinned to a major version at the first code PR, after a check
  of the licence, the transitive tree and the last release date (ADR-0008 criteria).
  `Testcontainers.Azurite` and `Testcontainers.Minio` are test-only.
- **Package validation.** `Directory.Build.props` validates every package against the 0.3.0
  baseline. The three Files packages have no 0.3.0 on NuGet, so each of their project files sets
  `<PackageValidationBaselineVersion></PackageValidationBaselineVersion>` (empty: package
  validation stays on, the baseline check is off). The first release of each package removes the
  line. `AddImageSource` is a new member of the public `IAdminModuleBuilder`, which ApiCompat
  reports as a break (CP0006). It is added as a **default interface member** (the body throws
  `NotSupportedException`; only AdminKit implements the interface, and the body is never reached).
  A default member is not a break, so `AdminKit.Abstractions` needs no
  `CompatibilitySuppressions.xml`. If `dotnet pack` still reports CP0006, the fallback is a
  suppression entry for that one member, with a `CHANGELOG.md` line. PR 1 shows the pack result.
- `InternalsVisibleTo`: `AdminKit.Files.Tests`, `AdminKit.IntegrationTests`.
- Target `net10.0` only, as every package here.

## 3. The storage port

### 3.1 Paths

A **path** is the logical object path in the store, for example `images/2026/logo.png`. It is
the same string in the UI, in the audit log, in the public URL and (after the optional key prefix)
in the store.

`AdminFilePath` is a public readonly struct. `TryParse(string, out AdminFilePath)` accepts only a
canonical path:

- Segments are separated by `/`. No leading or trailing `/`. No empty segment.
- A segment is 1 to 100 characters from `[a-z0-9._-]`, does not start with `.`, does not end
  with `.` or a space, and is not a Windows device name (`con`, `prn`, `aux`, `nul`, `com1`..`com9`,
  `lpt1`..`lpt9`, with or without an extension).
- The whole path is at most 400 characters and at most 8 segments deep.
- No `\`, no `%`, no control character, no `..`, no `:`.

`AdminFilePath` is the single check point. The service parses every path that comes from the UI
once, and every store parses it again at its entry (defence in depth: a store used outside the
module is safe too). `ToString()` gives the canonical text.

### 3.2 `IAdminFileStore`

The port is small. A store is thread-safe and registered as a singleton. Every method takes a
`CancellationToken`. Folders are not entries of their own: a folder exists when a path starts
with it. An empty folder is a marker object (section 3.3).

```csharp
public interface IAdminFileStore
{
    // One page of the direct children of a folder: sub-folders first, then files, by name.
    Task<AdminFilePage> ListAsync(AdminFilePath? folder, string? continuation, int pageSize, CancellationToken ct);

    // Writes the object only when the path is free. Never overwrites.
    Task<AdminFilePutOutcome> PutAsync(AdminFilePutRequest request, CancellationToken ct);

    Task<bool> DeleteAsync(AdminFilePath path, CancellationToken ct);            // false: not found
    Task CreateFolderAsync(AdminFilePath folder, CancellationToken ct);          // idempotent
    Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken ct); // only an empty folder
}

public sealed record AdminFilePutRequest(AdminFilePath Path, Stream Content, long Length,
    string ContentType, string CacheControl, string? ContentDisposition);   // Content is seekable
public enum AdminFilePutOutcome { Created, AlreadyExists }
public sealed record AdminFileEntry(AdminFilePath Path, bool IsFolder, long? Size,
    string? ContentType, DateTimeOffset? LastModified);
public sealed record AdminFilePage(IReadOnlyList<AdminFileEntry> Entries, string? Continuation, int SkippedCount);
```

- **Create only.** `PutAsync` is atomic: two admins that upload the same name at the same time
  get one `Created` and one `AlreadyExists`. Local: see 3.4 (`File.Move(overwrite: false)` is not
  trusted to be atomic). Azure: `IfNoneMatch = ETag.All`. S3: `If-None-Match: *`.
  Some S3-compatible services do not support it: the S3 option `ConditionalWrites` (default true)
  can be set to false. The store then checks with a HEAD request first, and the docs state the
  race.
- **Collision handling is in the pipeline, not in the store** (section 5.3): on `AlreadyExists`,
  the pipeline picks the next name and calls `PutAsync` again.
- **Listing.** `Continuation` is an opaque token (Azure and S3 give their own; local uses the
  last name). Page size 1 to 200, default 100. The marker object and the temp folder never show.
  `Size`, `ContentType` and `LastModified` come from the listing call, with no extra request for
  each entry.
- **Delete folder.** Succeeds only when the folder holds nothing except its marker. Otherwise
  `NotEmpty`. A missing folder is `NotFound`. The result type has these three values.
- **Keys the path type rejects.** A shared bucket or a shared directory (`KeyPrefix`) can hold
  names that `AdminFilePath` does not accept (upper case, spaces, a dot-file, a very long name).
  The store **skips** such an entry and counts it: `AdminFilePage.SkippedCount`. It logs one
  warning for each page with the count and no names (a name can hold personal data). It never
  throws for it, so one foreign key cannot make the store "not reachable". The page shows
  "N items are hidden because their names are not supported." when the count is above zero. Such an
  item cannot be opened, copied or deleted from AdminKit (no rename, no delete of unknown names).
  A contract test puts a foreign key directly with the SDK (or the file system) and checks the skip
  and the count on all three stores.
- **Errors.** A store throws `AdminFileStoreException` (public) with a `Kind`: `Unavailable`,
  `AccessDenied`, `NotFound`, `Invalid`. The message holds no secret, no connection string and no
  key. The service logs the inner exception and shows a general text. `OperationCanceledException`
  passes through.
- A member is added to the port only when the module needs it. No `ReadAsync`: the module never
  reads a file, the browser loads it from the public URL. No `Exists`: `PutAsync` is the check.

### 3.3 Folder marker

A blob store has no folders. An empty folder is a zero-byte object named `<folder>/.folder`.

- The name starts with a dot, so `AdminFilePath` never allows it as an upload name. It is
  created only by `CreateFolderAsync`. The listing hides it. A folder with files needs no marker,
  and the marker stays after the last file is deleted, so a folder does not vanish.
- The marker is public like every object, has `Content-Type: application/octet-stream` and no
  content. It exposes only that the folder exists.
- The local store uses a real directory and needs no marker.

### 3.4 Local file system store

- Option `AdminLocalFilesOptions.RootDirectory` (required, absolute). The directory is created
  when it is missing. The start check tests a write and a delete, and fails the start with a clear
  message.
- **Path traversal.** The path is already canonical. The store also (1) resolves the full path
  and checks that it starts with the full root plus the directory separator, (2) rejects a
  path where any existing segment is a symbolic link or a junction (`FileAttributes.ReparsePoint`
  or `LinkTarget`), and (3) opens with `FileMode.CreateNew`/move without overwrite, so it never
  follows a link planted at the target.
- **Create-only without a race.** `File.Move(overwrite: false)` is not used: on Unix .NET can
  fall back to an exists check and `rename`, and `rename` replaces a file, so two writers could
  both pass the check and one public file would be overwritten. The store instead (1) copies the
  content to `<root>/.tmp/<guid>` in the same volume, (2) **reserves the target** with
  `new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)`, which the
  operating system makes atomic (`O_CREAT|O_EXCL`, `CREATE_NEW`), and closes it, (3) replaces its
  own reservation with `File.Move(temp, target, overwrite: true)` (an atomic rename). When step 2
  throws "exists", the result is `AlreadyExists` and the temp file is deleted. When step 3 fails,
  the reservation and the temp file are deleted. A crash between steps 2 and 3 leaves an empty
  file; the next listing shows it, and the admin can delete it. The file system must support
  `O_EXCL` create (all local file systems do; a network file system without it is not supported,
  and the docs say so). A contract test starts 16 concurrent uploads of one path and expects one
  `Created` and 15 `AlreadyExists`, repeated 50 times, and checks that the stored bytes belong to
  the one winner.
- Writes (details above): Leftover temp files older than 24 hours are
  removed at the first list after start.
- File modes: the process default. The docs tell the host to give the process write access to the
  root only.
- `ContentType` of a listed file is derived from the extension with the same table as the upload
  (section 4.4), because the file system keeps no content type.
- Serving the files: section 9.

### 3.5 Azure Blob store (`AdminKit.Files.AzureBlob`)

`UseAzureBlob(o => ...)` on `AdminFilesBuilder`, namespace `AdminKit`. Options: `Container`
(required) and one of `ConnectionString`, or `ServiceUri` with an optional `TokenCredential`
(default `DefaultAzureCredential`, so managed identity works), or a ready `BlobContainerClient`
factory. `KeyPrefix` (optional). The client options set `Retry` (3 retries, exponential) and
`NetworkTimeout` explicitly; the defaults are not used. The container is created only when the
host sets `CreateContainerIfMissing` (default false, because the access level is a host decision).
`ListAsync` uses `GetBlobsByHierarchyAsync` with delimiter `/`.

### 3.6 S3 store (`AdminKit.Files.S3`)

`UseS3(o => ...)`. Options: `Bucket` (required), `ServiceUrl` (for R2 or MinIO), `Region`,
`AccessKey`/`SecretKey` or the default credential chain, `ForcePathStyle` (default false, true for
MinIO), `ConditionalWrites`, `KeyPrefix`, or a host-supplied `IAmazonS3` from DI. `AmazonS3Config`
sets `Timeout` and `MaxErrorRetry` explicitly. `ListObjectsV2` with delimiter `/`. Uploads use
`PutObject` with a known length (the pipeline gives a seekable stream), so no multi-part code is
needed up to the 100 MB hard cap. R2 and MinIO checks run in the contract tests (MinIO) and are
documented (R2).

## 4. Options, limits and content rules

### 4.1 `AdminFilesOptions`

| Option | Default | Rule |
|---|---|---|
| `PublicBaseUrl` | none, required | Absolute `https` URL (`http` only for a loopback host). No query, no fragment, no user info. A trailing `/` is removed |
| `MaxFileSize` | 25 MB | 1 byte to 100 MB (hard cap; the circuit carries the bytes, section 5.5) |
| `MaxFilesPerUpload` | 20 | 1 to 100 |
| `AllowedContentTypes` | the list in 4.4 | Only types from the supported table; a denied type (4.3) fails the start |
| `CacheControl` | `public, max-age=86400` | Q2. Checked for header-safe characters |
| `PageSize` | 100 | 10 to 200 |
| `ThumbnailMaxSize` | 1 MB | The list shows an image inline only up to this size; larger images show an icon, the dialog shows the image |
| `TempDirectory` | `Path.GetTempPath()` | Spool of uploads (section 5.2) |
| `MaxConcurrentUploads` | 4 | Process-wide limit (a semaphore) |

All start problems are reported together in one `OptionsValidationException`, as the other
modules do. The module needs no store check beyond "exactly one store": a missing or a second
store call is a start error.

### 4.2 Name normalization

`NameNormalizer` runs on the name that the browser gives, for every file and every new folder:

1. Take the last segment after `/` or `\` (the browser name is never a path).
2. Unicode form NFD, remove combining marks, form NFC. Lower-case with the invariant culture.
3. Replace every run of characters outside `[a-z0-9]` by one `-`, except the last `.` that
   starts the extension. Every other `.` becomes `-`, so `a.php.png` is `a-php.png`.
4. Trim `-` and `.` from both ends of the stem. A stem that is empty (for example a Cyrillic
   name, which has no ASCII letters) becomes `file`. Q6.
5. Cut the stem to 80 characters. The extension is lower-case, 1 to 10 characters, and must be in
   the table of 4.4. A name with no extension, or with an extension that is not allowed, is
   refused (it is not renamed).
6. A Windows device name gets a `-file` suffix on the stem.

The user sees the stored name in the result row ("Saved as `my-photo.png`").

### 4.3 Never allowed

These types and extensions are denied, also when a host lists them. The start fails when
`AllowedContentTypes` has one of them:

`text/html`, `application/xhtml+xml`, `image/svg+xml`, `text/xml`, `application/xml`,
`text/javascript`, `application/javascript`, `application/wasm`, `application/x-sh`,
`application/x-msdownload`, `application/java-archive`, `text/css`, `application/x-httpd-php`,
and the extensions `html htm xhtml shtml svg svgz xml xsl js mjs css wasm php phtml asp aspx jsp
sh bat cmd ps1 exe dll msi jar hta swf`.

Reason: a file in a public container is served from the host's storage origin (or the CDN
origin). HTML, SVG and script run in that origin when a browser opens the URL. The origin may hold
other public objects or share cookies with the host's site (section 10).

### 4.4 Supported table (default allow list)

| Extension | Content type | Check of the first bytes |
|---|---|---|
| `png` | `image/png` | `89 50 4E 47 0D 0A 1A 0A` |
| `jpg`, `jpeg` | `image/jpeg` | `FF D8 FF` |
| `gif` | `image/gif` | `GIF87a` or `GIF89a` |
| `webp` | `image/webp` | `RIFF....WEBP` |
| `avif` | `image/avif` | `ftyp` box with brand `avif` or `avis` |
| `pdf` | `application/pdf` | `%PDF-` in the first 1024 bytes |
| `mp4` | `video/mp4` | `ftyp` box |
| `webm` | `video/webm` | `1A 45 DF A3` |
| `mp3` | `audio/mpeg` | `ID3` or an MPEG frame sync |
| `txt` | `text/plain; charset=utf-8` | valid UTF-8, no NUL byte, in the first 8 KB |
| `csv` | `text/csv; charset=utf-8` | as `txt` |
| `json` | `application/json` | as `txt`, and the first non-blank byte is `{` or `[` |
| `zip` | `application/zip` | `PK 03 04` |

A host narrows the list by name (`AllowedContentTypes = ["image/png", "image/jpeg"]`). It cannot add
a type that is not in the table: a new type is a code change with its signature check. The
default `AllowedContentTypes` is every row except `zip` (Q8).

### 4.5 Headers set on upload

- `Content-Type`: from the table, **never from the browser** (`IBrowserFile.ContentType` is
  not read for a decision).
- `Cache-Control`: `CacheControl` option.
- `Content-Disposition: attachment` for `txt`, `csv`, `json` and `zip`, so that the browser
  downloads them and does not render text from the storage origin. A `pdf` is not an attachment
  (the browser opens it).
- Metadata: none from the user. No original file name is stored (it can hold personal data).
- `X-Content-Type-Options: nosniff` cannot be set on an Azure blob or S3 object. The local serving
  helper sets it (section 9). The docs tell the host to set it on the CDN or the custom domain.
  The module reduces the need: the stored type is exact, and the bytes were checked against it.

## 5. Upload pipeline

### 5.1 Steps for one file

```text
FilesPage -> FilesService.UploadAsync(folder, browserFile, progress, ct)
 1. EnsurePermissionAsync("files.upload")
 2. parse folder path; normalize the name (4.2); extension in the allow list (4.4)
 3. file.OpenReadStream(maxAllowedSize: MaxFileSize)            // streaming from the browser
 4. spool: copy 64 KB chunks to a temp FileStream (DeleteOnClose), count bytes,
    fail at MaxFileSize + 1 byte; report progress; keep the first 8 KB
 5. check the bytes against the extension's signature (4.4)      // no store call yet
 6. IAdminAuditLog.WriteAroundAsync(entry "files.upload", result mapper):
      attempted entry committed;
      loop over candidate names (5.3): store.PutAsync(...) until Created;
      result entry: succeeded/failed, target = final path, after = { size, contentType }
 7. dispose the temp file (finally), return the stored path and the public URL
```

Steps 1 to 5 refuse a file before anything is written to the store or the audit log. A refused
file is not audited (it changed nothing); the service logs the refusal code at Information level
without the file name.

### 5.2 Why a temp file

The store needs the length before it writes (S3 `PutObject`, the signature of Azure block upload
in one call) and the pipeline needs the first bytes before it commits to a write. A non-seekable
browser stream gives neither. A bounded temp file (at most `MaxFileSize`, deleted on close, in
`TempDirectory`) gives a seekable stream, the exact length, and no memory growth in the circuit.
The cost is local disk use, bounded by `MaxConcurrentUploads` x `MaxFileSize` (4 x 25 MB by
default). The temp file is created with `FileOptions.DeleteOnClose | Asynchronous` and a random
name, so a crash leaves a file only in the OS temp directory, which the OS cleans.

### 5.3 Collision handling

The first candidate is the normalized name. On `AlreadyExists` the next candidate is
`<stem>-2.<ext>`, then `-3`, up to `-20`; then `<stem>-<6 random hex>.<ext>`. A file is never
overwritten and never silently lost. The result row shows the final name. Two admins with the same
name get two files.

### 5.4 Several files

The page uploads the selected files one after another (the circuit is one connection; parallel
streams do not help). `MaxFilesPerUpload` caps the selection; extra files are listed as refused.
Each file has its own row, its own result, and its own audit pair. One refused file does not stop
the others. The admin can cancel the whole batch; the file in flight is cancelled and its temp
file is removed.

### 5.5 Blazor constraints

- `InputFile` streams from the browser to the circuit in chunks over the SignalR connection. A
  file counts against the circuit's bandwidth and the hub message size, so the default limit is
  25 MB and the hard cap is 100 MB. The docs say that a larger file needs a direct upload (not in
  v1).
- `OpenReadStream(maxAllowedSize)` throws `IOException` when the browser file is larger. The
  service maps it to "too large". `IBrowserFile.Size` is declared by the browser and is not
  trusted: the pipeline counts the real bytes.
- A closed tab or a lost circuit cancels the token. The pipeline stops, closes the temp file, and
  writes the `failed` audit entry when the store call had started. The store cannot keep a half
  object: local uses temp then move, Azure and S3 commit at the end of the request.
- The hub message size and the circuit timeouts are host settings. A **spike in PR 1** measures
  a 25 MB and a 100 MB upload in a real browser (Playwright) with the default hub options, and
  records the result in the guide. If the default hub options fail below 25 MB, the plan changes
  before more code is written (Q9).
- The drop zone is an `InputFile` that covers the zone (opacity 0), so drag and drop works
  without custom JavaScript. A small module `files.js` (copy to clipboard) loads through the
  existing nonce and `strict-dynamic` rule, as `adminkit-session.js` does.
- `accept` on the input comes from `AllowedContentTypes`. It is a hint only; the server check is
  the rule.

## 6. Permissions and service rules

| Permission | Grant to | Sensitive | Needed for |
|---|---|---|---|
| `files.view` | Admin, Manager | no | The page, the listing, copy URL |
| `files.upload` | Admin | no | Upload, create folder |
| `files.delete` | Admin | no (Q5) | Delete a file, delete an empty folder |

- Module ID `files`; routes `/files` (the folder is the query value `?folder=a/b`).
- Menu: one group `files` with one item "Files". The page has `[AdminPermission("files.view")]`.
- Every `FilesService` method calls `EnsurePermissionAsync` first (module rule 8), also when the
  page already hides the button.
- The module registers no admin endpoint and no user tab.

## 7. The page

One page, `FilesPage`, in the AdminKit shell (`AdminPage`, MudBlazor behind the wrapper
components).

- **Header:** breadcrumb of the folder (each part is a link), "New folder", "Upload". A banner:
  "Files are public. Anyone with the link can open them."
- **List:** one row per entry. Columns: name (folder icon or an image thumbnail up to
  `ThumbnailMaxSize`, else a type icon), size, type, modified time (formatted for the culture), actions:
  Preview, Copy URL, Delete. A folder row opens the folder. "Load more" appears when the store gave
  a continuation. The stored URL is built by `PublicUrlBuilder` for each row, never saved.
- **Upload panel:** a drop zone with the text "Drop files here or choose files", the limit
  and the allowed types. After a selection, one row per file: name, status
  (queued, uploading with a progress bar and percent, saved as `<name>`, refused with a reason),
  and a Cancel button. Copy URL appears on a saved row. "Clear" removes finished rows.
- **Preview dialog:** an image shows scaled (`max-width: 100%`); a pdf, a video and an audio file
  show the URL and a link that opens in a new tab with `rel="noopener noreferrer"`; every type shows
  the full URL with Copy.
- **Copy URL:** `navigator.clipboard.writeText` (secure context). Without it, the URL is shown in
  a read-only field with the text selected. A snackbar says "URL copied".
- **Delete dialog:** shows the path and the URL, and says that the link stops working and that
  cached copies can stay in browsers and on a CDN. Buttons: Cancel, Delete (error colour).
  The same dialog serves an empty folder. A folder that is not empty shows "The folder is not empty.".

States:

| State | Display |
|---|---|
| Loading | table skeleton rows |
| Empty root | text "No files yet.", and an Upload button when the admin may upload |
| Empty folder | text "This folder is empty.", Upload and "Delete folder" |
| Store unavailable | alert "The file store is not reachable." with Retry; the list is empty; the log has the cause |
| Access denied by the store | alert "The file store refused access. Check its credentials." |
| No `files.upload` | no drop zone, no New folder |
| No `files.delete` | no Delete buttons |
| Forbidden | the standard denied page |
| Narrow (360 px) | the table becomes stacked cards: name, then size and date, then the three actions as icon buttons with labels; no horizontal scroll |

All text is in a resource file (`FilesStrings`). Every icon button has an accessible name.

### 7.1 Image preview and the CSP

The admin CSP is `img-src 'self' data:`, so an image from the public base URL (another origin)
is blocked. The plan adds one member to `IAdminModuleBuilder`:
`AddImageSource(string origin)`. The security header code reads the registered origins and adds
them to `img-src` (only on pages of the admin branch; the origins come from code, never from
data). The module registers the origin of `PublicBaseUrl`. `AddImageSource` is public and writes into a response header, so it accepts only an **origin**:
`scheme://host[:port]` with scheme `https` (or `http` for a loopback host), a host of letters,
digits, `.` and `-` (or a bracketed IPv6 literal), an optional port, no path, no query, no user
info, and none of `*`, `'`, `;`, `,` or whitespace. Anything else throws `ArgumentException` at
once, so a bad value cannot add a directive. Duplicates are merged. A unit test lists the
rejected forms (`*`, `https://*.example.com`, `https://a.example.com;script-src *`,
`https://a.example.com/path`, `'self'`, a value with a space or a newline, `javascript:`). The
member is a default interface member (section 2). This is a small core change in
`Security/AdminSecurityHeaders.cs` and the builder. It is in PR 1 with its own tests. The other
choice (a `data:` URL read through the store) needs a `ReadAsync` on the port and sends the bytes
through the circuit again, so it is not used. Q1.

## 8. Audit

`IAdminAuditLog.WriteAroundAsync` with a result mapper, as in the subscriptions module: the
blob call is outside the AdminKit transaction, so there is an `attempted` entry before and a
`succeeded` or `failed` entry after.

| Action | Target type | Target ID | After |
|---|---|---|---|
| `files.upload` | `file` | final path | `{ size, contentType }` |
| `files.delete` | `file` | path | none (`before`: `{ size, contentType }`) |
| `files.folder.create` | `folder` | path | none |
| `files.folder.delete` | `folder` | path | none |

- A delete of a missing path is `failed` with the reason `not_found`. A non-empty folder is
  `failed` / `not_empty`.
- The audit holds no file bytes, no original browser name and no public URL.
- The Files packages call only `IAdminAuditLog`. They have no database code.

## 9. Serving local files

A public URL needs a server. For Azure and S3 it is the storage endpoint or a CDN. For the local
store the host serves the directory:

```csharp
app.UseAdminLocalFiles("/uploads");   // before MapAdminKit; PublicBaseUrl = "https://host/uploads"
```

`UseAdminLocalFiles` is a thin wrapper over `UseStaticFiles` with: `PhysicalFileProvider` on the
root (no link following), `ServeUnknownFileTypes = false`, the content type table of 4.4 (not the
framework default table), `X-Content-Type-Options: nosniff`,
`Content-Security-Policy: default-src 'none'; sandbox`, the `Cache-Control` option, and
`Content-Disposition: attachment` for the types of 4.5. It does not list directories. It runs
before the admin branch and needs no admin cookie. The `.tmp` and every dot path return 404.

## 10. Security analysis

| Threat | Control |
|---|---|
| Path traversal in an upload name, a folder name or a path in the URL | Name normalization (4.2); `AdminFilePath` check in the service and again in each store; local full-path root check, no link following, `CreateNew`; contract and unit tests with `..`, `..\`, `%2e%2e`, NUL, absolute path, UNC path, drive letter, overlong, dot-file and device names |
| Stored XSS: HTML, SVG, XML or script uploaded and opened from the public URL | Deny list (4.3) fails the start; the extension and the signature must both match the table; the browser type is ignored; text types are `attachment`; the local server uses `sandbox` and `nosniff` |
| Polyglot (valid image header with HTML after it) | The stored type is the image type; a browser that honours it renders an image. With `nosniff` at the origin, no sniffing. Not fully removed on Azure and S3 without `nosniff`: the docs require a CDN or custom domain header, or a storage domain that holds nothing else of value |
| MIME sniffing by an old browser | `nosniff` (local helper); exact stored type; docs for the CDN |
| Cookie or credential reach from a hostile object | The docs say: serve files from a **separate origin** (storage domain, or a CDN host that is not a parent of the app's cookie domain). The docs warn about it; there is no code check (Q12) |
| Public container exposure and listing | The module only needs object read anonymously. The docs give the checklist: Azure access level **Blob** (never **Container**, which lists), S3 bucket policy `s3:GetObject` only (no `s3:ListBucket` for everyone), block public ACLs. The admin lists with its own credential. The start does not call the network |
| Wrong data made public | Banner on the page; no private mode in v1; the docs say so |
| Disk and bandwidth abuse by a (compromised) admin | Per-file size cap, per-batch file cap, process-wide concurrency cap; the permission `files.upload` is separate from view |
| Zip bomb, image bomb | The module never opens a file (no decode, no unzip, no resize), so there is no bomb in the process. The browser opens an image it loads |
| CSRF on the upload and the delete | The page is a Blazor Server circuit. Every action is an event on the circuit's SignalR connection. The hub requires the `AdminKit` policy, so the connection is made with the admin cookie, and an event goes only to the circuit that the browser tab owns (the circuit ID and its connection are not known to a third-party site). The module adds no HTTP endpoint and no form post, so there is nothing to forge across sites. An integration test shows that a request without the admin cookie reaches neither the page nor the hub |
| Permission bypass by a direct service call | `EnsurePermissionAsync` in every service method (6) |
| Secrets in logs and the audit | The store exceptions hold no connection string or key; the audit has no URL query (the URL has none); options with secrets implement no `ToString` |
| Cache poisoning by delete and re-upload of the same name | Default `Cache-Control` is one day (Q2). The delete dialog warns about cached copies |
| Log or UI injection by a file name | The name is normalized before it is shown, logged or audited. The listing shows names from the store as text, never as markup |
| Time-of-check/time-of-use on a name | `PutAsync` is create-only and atomic (3.2) |
| Dependency risk | One reviewed SDK for each cloud package (ADR-0013); NuGetAudit and the CI vulnerable-package check cover them |

## 11. Errors, timeouts

- Every store call has a timeout through the SDK options (Azure `NetworkTimeout`, S3 `Timeout`;
  local uses the cancellation token of the circuit plus a 60 second operation limit). The retry is
  the SDK retry for transient errors only. No call relies on a default.
- The service maps an exception to a result: `Refused(reason)`, `NotFound`, `Conflict`,
  `Unavailable`, `Denied`. The page shows text from a reason code. A store exception detail goes to the
  log with the module ID and no secret.
- A store call that times out can still have written the object. The `failed` audit entry says
  `timeout`, and the page text says "The result is not known. Check the list." The list reload is
  the check (and `AlreadyExists` makes a second try safe).

## 12. Tests

STDD: the scenarios of section 13 are written first as failing tests.

| Layer | Where | What |
|---|---|---|
| Unit | `tests/AdminKit.Files.Tests` | `AdminFilePath` and `NameNormalizer` table tests (traversal list in 10, Unicode, RTL override, length); signature checks (a real small sample of each type, and a polyglot); `PublicUrlBuilder` (escaping `space`, `+`, `%`, `#`, `?`, non-ASCII; base with a path; trailing slash); options validation (every start rule, all problems in one exception); the pipeline with a fake store (lying `Size`, stream over the cap, cancel in the middle, collision suffix and the random fallback, store `Unavailable`, `AlreadyExists` race); `FilesService` permission matrix with NSubstitute (every method, every permission, `EnsurePermissionAsync` first); audit calls (action, target, after, `failed` on error); a reflection test: no Files assembly references EF Core |
| Component | same project (bUnit) | each state of the page in section 7; the drop zone and the file rows; the delete dialog; hidden controls without `files.upload` and `files.delete`; the page cancels the batch on dispose |
| Store contract | same project, one abstract class `FileStoreContractTests` | create-only `PutAsync` (and 8 parallel puts of one path give one `Created`); list of folders and files, prefix isolation, continuation over more than one page, empty folder with marker, marker hidden; delete, delete a missing path, delete folder (empty and not); keys with a space, `+`, `%`, non-ASCII; the stored `Content-Type` and `Cache-Control` read back with an anonymous HTTP GET of the public URL; 1 byte and 25 MB objects |
| Contract targets | the same tests, three fixtures | `LocalFileStore` in a temp directory (in process, no Docker); Azure Blob on **Azurite** (`Testcontainers.Azurite`); S3 on **MinIO** (`Testcontainers.Minio`) with an anonymous read policy. The local fixture also runs the traversal and link tests |
| Integration | `tests/AdminKit.IntegrationTests` (Postgres until #87), scenario `Files` in the test host with a local store | upload through the real circuit with Playwright `SetInputFilesAsync`; the file is in the directory and served by `UseAdminLocalFiles` with `nosniff`, the sandbox CSP and the right type; the audit page shows both entries; an admin with `files.view` only has no upload control and a forged service call is denied; no request without the admin cookie reaches the page; the image preview loads (the CSP allows the origin) |
| Style | same project, as `ShellPageStyleTests` | the Files page at 360 and 1280 px: the stylesheets load, inputs and buttons have a visible border or background, no horizontal overflow, the empty state and a list with long names and a long URL |
| Packed host | `tests/AdminKit.PackageTests` | `PackagedHost` packs `AdminKit.Files` too and a host that uses the **packed** package (local store, no Azure or S3) runs the Files page style test at 360 and 1280 px and one upload. Azure and S3 packages are packed and restored in a host (compile and DI start with a fake config, no network) |
| Hosts on three databases | after #87 | the Files scenario runs in the test host only on PostgreSQL. The module does not touch the database, so the other providers need no Files test; one smoke upload on SQLite shows that the module works with it |

Coverage: the Files projects must stay at the repo's coverage level. The cloud adapters are
covered by the contract tests that need Docker (a CI step that already has Docker).

## 13. Scenarios (Given / When / Then)

| ID | Given / When / Then |
|---|---|
| F1 | Given an admin with `files.view` and an empty store, when the admin opens `/files`, then the page shows "No files yet." and the banner "Files are public" |
| F2 | Given a store with a folder `images` and the file `logo.png`, when the admin opens `/files`, then the folder row shows first and the file row shows name, size, type and date |
| F3 | Given more entries than the page size, when the admin selects "Load more", then the next page adds to the list with no repeated entry |
| F4 | Given an admin with `files.upload`, when the admin drops three valid files, then each file shows a progress bar and ends as "Saved as ..." and each row has Copy URL |
| F5 | Given a file `My Photo (1).PNG` with valid PNG bytes, when it is uploaded to `images`, then the stored path is `images/my-photo-1.png` and the URL is `PublicBaseUrl/images/my-photo-1.png` |
| F6 | Given `images/logo.png` exists, when the admin uploads another `logo.png` to `images`, then the new file is `images/logo-2.png`, the old file is unchanged, and the row says "Saved as logo-2.png" |
| F7 | Given two admins upload `a.png` to the same folder at the same time, then both succeed with two different paths and no bytes are lost |
| F8 | Given `MaxFileSize` of 1 MB, when a file of 2 MB is uploaded, then it is refused with "The file is larger than 1 MB." and nothing is written to the store or the audit log |
| F9 | Given a browser that declares `Size` 100 bytes but sends 5 MB, when the file is uploaded, then the pipeline stops at the limit and refuses it |
| F10 | Given a file `page.html`, `vector.svg` or `run.exe`, when it is uploaded, then it is refused with "This file type is not allowed." |
| F11 | Given a file `photo.png` with HTML bytes, when it is uploaded, then it is refused with "The content does not match the file type." and the browser-declared type is ignored |
| F12 | Given a host sets `AllowedContentTypes` to `image/svg+xml` or `text/html`, when the host starts, then the start fails and names the type |
| F13 | Given a name `../../etc/passwd.txt` or `..\..\a.png`, when it is uploaded to the root, then the stored path has no `..` and no separator from the name (`passwd.txt`, `a.png`) |
| F14 | Given a folder name `..`, `a/../b`, `.hidden` or `con`, when the admin creates a folder, then it is refused or normalized to a safe name and no path outside the root exists |
| F15 | Given a symbolic link inside the local root that points outside it, when the admin lists, uploads into or deletes under that link, then the store refuses with `Invalid` and touches no file outside the root |
| F16 | Given an upload, then the stored object has `Content-Type` from the table, `Cache-Control` from the option, and a text type has `Content-Disposition: attachment` |
| F17 | Given an uploaded file, when a client gets the public URL without credentials, then the response is 200 with the same bytes and the stored headers (local, Azurite, MinIO) |
| F18 | Given the admin clicks Copy URL on a row, then the clipboard holds the exact public URL, and without clipboard access the URL shows in a selected read-only field |
| F19 | Given an image up to `ThumbnailMaxSize`, then the row shows it inline and the browser loads it with no CSP violation; a larger image shows an icon and opens in the preview dialog |
| F20 | Given an admin with `files.upload`, when the admin creates the folder `docs`, then it shows in the list while empty and survives a reload, and the marker object never shows |
| F21 | Given an empty folder, when the admin deletes it and confirms, then it disappears; given a folder with a file, then the delete is refused with "The folder is not empty." |
| F22 | Given a file, when the admin selects Delete, then a dialog shows the path and the URL; Cancel changes nothing; Delete removes the object and the row |
| F23 | Given the file was deleted by another admin, when the admin confirms the delete, then the page shows "The file does not exist any more." and reloads the list |
| F24 | Given an admin with only `files.view`, then no drop zone, New folder or Delete button shows, and a direct call of the service for upload or delete throws the forbidden exception |
| F25 | Given an admin without `files.view`, when the admin opens `/files`, then the page is denied and the menu item is hidden |
| F26 | Given an upload, then the audit log has `files.upload` `attempted` and `succeeded` entries with the final path, size and type; a delete has `files.delete` entries; a store error gives `failed` |
| F27 | Given the store is unreachable, when the admin opens the page, then the alert "The file store is not reachable." with Retry shows, no stack trace shows, and the log has the cause with no secret |
| F28 | Given the circuit closes in the middle of an upload, then the temp file is deleted, no partial object exists in the store, and the audit has a `failed` entry |
| F29 | Given the viewport is 360 px or 1280 px, then the Files page has no horizontal scroll, the controls have a visible border or background, and the stylesheets load, also in a host that uses the packed packages |
| F30 | Given the Files assemblies, then none references EF Core and none uses `AdminKitDbContext` |
| F31 | Given a host with no store, or with two stores, when it starts, then the start fails with a message that names the problem; a `PublicBaseUrl` without `https` (not loopback), with a query, or empty fails too, all problems in one exception |
| F32 | Given `UseAdminLocalFiles("/uploads")`, then a request for `/uploads/a.png` returns 200 with `nosniff` and the sandbox CSP, `/uploads/.tmp/x`, a directory path and a `..` path return 404, and no admin cookie is needed |
| F33 | Given a path with a space, `+`, `%` or non-ASCII (if it were allowed by a store listing), then the URL shows percent-encoded segments and the encoded URL returns the object |
| F34 | Given 21 files with `MaxFilesPerUpload` 20, then 20 upload and the 21st row says "Too many files selected." |
| F35 | Given a shared directory or bucket that holds a key the path type rejects (for example `Bad Name.PNG`), when the admin lists the folder, then the entry is skipped, the page shows "1 item is hidden because its name is not supported.", the list loads, and the log has a warning with the count and no name (local, Azurite, MinIO) |
| F36 | Given `AddImageSource` gets `*`, `https://a.example.com;script-src *`, a path, a space or `javascript:`, then it throws `ArgumentException`; given `https://cdn.example.com`, then `img-src` of the admin pages lists it once |
| F37 | Given 16 concurrent uploads of the same path to the local store, then exactly one returns `Created`, 15 return `AlreadyExists`, and the file holds the bytes of the winner only (repeated 50 times) |
| F38 | Given `dotnet pack`, then the three Files packages pack with package validation on and no baseline, and the existing packages pass the 0.3.0 baseline with the new `IAdminModuleBuilder` member |

## 14. Public API (ADR-0009, ADR-0010)

Public: `AddAdminFiles`, `AdminFilesBuilder`, `AdminFilesOptions`, `AdminLocalFilesOptions`,
`UseLocalFileSystem`, `UseAdminLocalFiles`, `IAdminFileStore` and its data types (`AdminFilePath`,
`AdminFilePutRequest`, `AdminFilePutOutcome`, `AdminFileEntry`,
`AdminFilePage`, `AdminFileFolderDeleteOutcome`, `AdminFileStoreException`, `AdminFileStoreErrorKind`),
`FilesPage` (a public routable component, ADR-0010), the options and `UseAzureBlob` and `UseS3`
with their option types, and `IAdminModuleBuilder.AddImageSource` (core, `AdminKit.Abstractions`).
Everything else is `internal`. Every public member has XML docs and a line in
`PublicAPI.Unshipped.txt`. The port is a public extension point (a host can write its own store,
for example for another cloud), so a new member of `IAdminFileStore` is a breaking change; the
plan therefore keeps it to five members (3.2).

## 15. Build, CI, release, docs

- **Merge order: #87 merges first.** Every Files PR is built on `main` and merges `main` again
  after #87 lands, before it is marked ready. The two efforts share files; the second to merge
  resolves them by hand:

  | Shared file | #87 | Files |
  |---|---|---|
  | `AdminKit.slnx` | adds provider and provider test projects | adds three source projects and one test project |
  | `Directory.Build.props`, new `Directory.Build.targets` | exact-version project reference rule, package tags | package tags and the empty baseline in the Files project files (no change of the props file is planned) |
  | `scripts/check.sh` | one step for each provider test project | a "files tests" step |
  | `.github/workflows/release.yml` | package count | package count (+3) |
  | `.github/workflows/ci.yml` | SQL Server container, provider tests | none planned |
  | `tests/AdminKit.TestHost` (Program, scenarios, project file) | removes `UseNpgsql`, picks a provider | adds the scenario `Files` and a project reference |
  | `tests/AdminKit.IntegrationTests` | moves the suites into shared files and runs them for each provider | adds `Files/` tests and a style test |
  | `tests/AdminKit.PackageTests` (`PackagedHost`, project) | one packaged host for each provider | packs the Files packages and runs the Files page |
  | `samples/AdminKit.Sample` | removes `UseNpgsql`, adds a provider package | adds `AddAdminFiles` with the local store |
  | `README.md`, `docs/README.md`, `docs/architecture.md` | package table, provider docs | package table, Files section |
  | `CHANGELOG.md`, `docs/adr/README.md` | entry, ADR 0012 | entry, ADR 0013 |

  To keep the overlap small, the Files test code lives in new files and folders (`Files/`,
  `Scenarios/FilesScenario.cs`), and the edits to the shared files are single added lines or
  blocks. The Files module has no database code, so after #87 the Files tests run on the default
  provider of the test host only.
- CI `test` job: no change of the job name (it is a required check). The Docker images of Azurite and
  MinIO are pulled by Testcontainers on the GitHub-hosted runner (Docker is there). A contract
  fixture that cannot reach Docker fails, it is not skipped, as the Postgres tests.
- `lint` job: `dotnet pack` with package validation covers the three packages.
- `security` job: covers the two new dependencies. A new dependency is also a Dependabot entry.
- Docs in the code PRs: `docs/files.md` (host guide: setup for each store, the public access
  checklists for Azure, S3, R2 and MinIO, the CDN header table, separate origin, limits, local
  serving), `docs/architecture.md` (packages diagram, "Files" section), `README.md`, the module
  list in `docs/modules.md` if needed, `CHANGELOG.md` `[Unreleased]`, ADR-0013, the sample host
  (`samples/AdminKit.Sample`: local store under a temp folder).
- Public repo rule: every example uses `example.com`, `images`, `logo.png`, `AccountName=devstore`
  style placeholders. Azurite and MinIO test credentials are the well-known development ones, set in
  the test code and not in docs.

## 16. PR split

Each PR: `scripts/check.sh` passes, `CHANGELOG.md` entry, `PublicAPI.Unshipped.txt` lines.

1. **PR 1: `AdminKit.Files` core.** Port and types, `AdminFilePath`, name and type rules, options
   and start checks, local store, `UseAdminLocalFiles`, pipeline, service, permissions, audit,
   page with all states, `AddImageSource` in the core, the circuit upload spike (5.5), unit, bUnit,
   local contract, integration and style tests, sample, `docs/files.md` (local part), ADR-0013.
2. **PR 2: `AdminKit.Files.AzureBlob`.** Store, options, Azurite contract fixture, docs part.
3. **PR 3: `AdminKit.Files.S3`.** Store, options, MinIO contract fixture, docs part (AWS, R2).
4. **PR 4: packaging (done in #88 part 4).** `PackagedHost` and the packed style test, release count, README,
   architecture. Closes #88.

PR 2 and PR 3 need only PR 1 and can run in parallel.

## 17. Decisions and open questions

| # | Question | Status | Answer |
|---|---|---|---|
| D1 | Module ID, routes | Decided | `files`, `/files` |
| D2 | URL | Decided (owner) | `PublicBaseUrl` + path, built on read, never stored |
| D3 | Create only, no overwrite, no rename | Decided (owner) | Section 3.2 |
| D4 | Which database does Files use | Decided | None; audit through `IAdminAuditLog` |
| D5 | Original browser name | Decided | Not stored, not audited |
| Q1 | Image preview from another origin needs the CSP `img-src` to allow it. Add `IAdminModuleBuilder.AddImageSource(origin)` to the core? | Decided (owner accepted) |  yes (7.1). The core change is small and independent of #87 |
| Q2 | Default `Cache-Control` | Decided (owner accepted) |  `public, max-age=86400`. A delete and re-upload of one name can then show the old file for a day. `immutable` for one year is faster but unsafe for that case |
| Q3 | SVG | Decided (owner accepted) |  denied in v1, no opt-in. A safe SVG needs a sanitizer (a new dependency) or a sandboxed origin |
| Q4 | Delete a folder that is not empty | Decided (owner accepted) |  refuse in v1 (delete files first). A recursive delete needs its own permission and a count in the dialog |
| Q5 | Is `files.delete` sensitive (MFA session)? | Decided (owner accepted) |  no. The dialog is the guard. Sensitivity is fixed in the module code and a rename or change breaks hosts, so decide before release |
| Q6 | Names with no ASCII letters (for example Cyrillic) | Decided (owner accepted) |  ASCII-only paths; Latin diacritics are folded; other scripts give `file`, `file-2`. Unicode paths mean percent-encoded URLs and Unicode normalization risks |
| Q7 | Default and hard size limit | Decided (owner accepted) |  25 MB default, 100 MB hard cap, pending the spike (5.5) |
| Q8 | Is `zip` in the default allow list? | Decided (owner accepted) |  not default (it is in the table, a host adds it) |
| Q9 | If the spike shows that the circuit cannot carry 25 MB with the default hub options | Decided (owner accepted) |  lower the default to what works and document the hub option; no custom endpoint in v1 |
| Q10 | `KeyPrefix` option for the cloud stores | Decided (owner accepted) |  yes. It is a bucket sharing need. `PublicBaseUrl` must then map to the prefix. If the owner wants no prefix, drop it from 3.5 and 3.6 |
| Q11 | `UseAdminLocalFiles` helper in scope | Decided (owner accepted) |  yes. Without it, the local store has no safe way to serve files |
| Q12 | The `AppHost` same-site check (section 10) | Decided (owner accepted) |  drop it. A guess is unreliable; the docs warning is enough |
| Q13 | ADR number | Decided (owner accepted) | `0013` is used here because #87 uses `0012`. The second PR to merge renumbers if needed |
| Q14 | `files.view` also to Manager | Decided (owner accepted) |  yes (read only). Upload and delete: Admin only |

## Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | The circuit is a poor carrier for big files | Spike in PR 1; the cap; the docs; direct upload is a later plan |
| R2 | Public objects served from a shared origin run hostile content | Deny list, signature check, `attachment`, `nosniff` and separate-origin docs |
| R3 | S3-compatible services differ (conditional write, path style, checksum headers) | `ConditionalWrites` and `ForcePathStyle` options; MinIO contract tests; R2 documented from its docs |
| R4 | #87 changes shared lists and project layout | Section 2 and 15: no shared source file; one rebase of lists |
| R5 | Azure and S3 SDKs change their API | Pinned major versions; the adapters are small; the contract tests catch a change |
| R6 | A timed-out put wrote the object, audit says `failed` | Section 11 |

## 18. Implementation notes (PR 1)

Where the code differs from sections 1 to 17, and what the build showed.

- **Inline panels, not dialogs.** The shell has no MudBlazor dialog provider, so the preview and the
  delete confirmation are inline panels above the list (the delete panel has `role="alertdialog"`
  and shows the path, the URL and the warning). The behaviour of section 7 is the same.
- **No stylesheet of the module.** The shell loads only `adminkit.css`, and a module cannot add a
  stylesheet. The page uses the MudBlazor grid for the stacked layout at 360 px and a few inline
  `style` attributes (the admin CSP allows them). The script `files.js` (copy, select a field) is
  loaded with `import()` as `adminkit-session.js` is.
- **Result types.** `PutAsync` returns `AdminFilePutOutcome`; `DeleteFolderAsync` returns
  `AdminFileFolderDeleteOutcome`. `AdminFilesBuilder.UseStore` is the public way to register a
  store (the local store, the cloud packages and a host store use it).
- **Permission check.** A write checks `files.view` and its own permission in a short
  `IAdminUnitOfWork` (a fresh read, as `AdminKit.StoreBilling` does), then calls the audited store
  operation outside the unit.
- **Progress.** The service reads off the render thread, so the page renders progress with
  `InvokeAsync(StateHasChanged)`. A direct `StateHasChanged` call stalled the upload in the browser
  test; the integration test now covers it.
- **Spike result (section 5.5).** With the default hub options, a file of 25 MB and a file of
  100 MB both upload through the circuit in a Chromium test on a local connection (about 1 to 3
  seconds). The limits stay as planned. A slow network is slower; the docs say so. The integration
  test keeps both sizes.
- **Test host.** `AdminKit:Files` (a directory) adds the module with the local store and serves it at
  `/uploads`; `AdminKit:FilesPublicBaseUrl` and `AdminKit:FilesMaxMegabytes` set the URL and the
  limit. `SignInHost.CreateAsync` has a new optional `kestrelPort`, so a test knows the origin
  before the host starts.
- **Review fixes.** The public server uses `RegularFilesFileProvider` (no link of any kind is
  followed, resolved below the real root). `AdminFilePage.SkippedCount` is counted once, on the page
  where the listing passes the entry; the local store counts its skipped entries on the last page, and
  the page sums the counts of the pages. The loopback test of `AddImageSource` parses the host
  (`localhost` or a loopback IP address). A permission that is removed while the page is open gives
  the text "You do not have permission for this action." in the list, the folder form, the delete
  panel and the upload rows, and the page reads its permissions again.
- **After #87.** The Files project sets `AdminKitFirstRelease` (the baseline mechanism of #87) in place
  of an empty baseline version. The Files test project references the shared framework, as the other
  test projects do, so restore needs no `NuGetAudit=false`. The release package count is 8.
- **Azure (PR 2).** `UseAzureBlob`; the contract tests also run on Azurite (`Category=Docker`, with
  `--skipApiVersionCheck`). The shared contract changed in two places: across pages the order is the
  order of the storage (a blob store cannot sort folders before files over all pages), and the
  skipped count is only checked as a sum. The local store keeps its stronger order (own test).
- **Packed-host test, Azure and S3** stay in PR 4, PR 2 and PR 3.

## Revision log

- Round 1: first plan, for review.
- Round 2: plan review (c2574c1). (1) Package validation: empty baseline for the new packages,
  `AddImageSource` as a default interface member and origin-only (2, 7.1, F36, F38). (2) Shared
  files with #87 listed, merge order set: #87 first (15). (3) Local create-only without
  `File.Move(overwrite: false)`: reserve with `CreateNew`, then rename (3.4, F37). (4) Keys that
  the path type rejects are skipped and counted (3.2, F35). The CSRF reasoning names the circuit
  and the hub policy, not an antiforgery token. Q1 to Q14 are decided.
- Round 3: PR 1 implemented. Section 18 lists the differences and the spike result.
