# Files module

`AdminKit.Files` lets an admin upload static files (images, documents), organize them in folders,
and copy a permanent public URL. Plan: [plans/files.md](plans/files.md). Decision:
[ADR-0013](adr/0013-files-module.md).

The module does not use the database. The files live only in the file store. Audit entries go
through the AdminKit audit log.

> **Every file is public.** Anyone who has the URL can open the file. There are no private files
> and no signed URLs. Do not upload personal or secret data.

## Add the module

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddFiles(o => o.PublicBaseUrl = "https://example.com/uploads")
    .UseLocalFileSystem(o => o.RootDirectory = "/var/app/files");

// The local store needs a server for its files. Call it before MapAdminKit.
app.UseAdminLocalFiles("/uploads", "/var/app/files");
app.MapAdminKit("/admin");
```

Call exactly one `Use...` method to choose the store. The start fails with none or with two, and
reports all option problems together.

| Store | Package | Method |
|---|---|---|
| Local directory | `AdminKit.Files` | `UseLocalFileSystem` |
| Azure Blob Storage | `AdminKit.Files.AzureBlob` | `UseAzureBlob` |
| S3-compatible (AWS S3, R2, MinIO) | `AdminKit.Files.S3` | `UseS3` |

You can write your own store: implement `IAdminFileStore` and register it with
`AdminFilesBuilder.UseStore`. The store never overwrites a file and has no rename.

## Azure Blob storage

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddFiles(o => o.PublicBaseUrl = "https://example.blob.core.windows.net/files")
    .UseAzureBlob(o =>
    {
        o.Container = "files";
        o.ServiceUri = new Uri("https://example.blob.core.windows.net");
        o.Credential = new ManagedIdentityCredential();   // from Azure.Identity, in your host
    });
```

Reach the container in one of three ways (the start fails with none or with two): `ConnectionString`
(a secret; keep it in your secret store), `ServiceUri` with a `Credential`, or `ContainerClientFactory`
(your own client).

| Option | Default | Rule |
|---|---|---|
| `Container` | required | 3 to 63 lower-case letters, digits and hyphens |
| `KeyPrefix` | none | A folder inside the container, for example `media/uploads`. It is not in the public path, so `PublicBaseUrl` must point to it (`https://example.blob.core.windows.net/files/media/uploads`) |
| `CreateContainerIfMissing` | false | Creates the container with **no** public access |
| `NetworkTimeout` | 2 minutes | One network call to the storage |
| `MaxRetries` | 3 | Exponential retry of transient failures |

How it works: a write uses `If-None-Match: *`, so two uploads of one path never overwrite each other. Each write also stores a random upload ID in the blob metadata, so a retry of the SDK after a lost reply (which meets its own blob) is told from a real clash and does not leave a duplicate. `ServiceUri` must not carry a query string (a SAS token is not supported). An
empty folder is the blob `<folder>/.folder` (no content; the list hides it). The module sets
`Content-Type`, `Cache-Control` and, for text, JSON and zip, `Content-Disposition: attachment`. A blob
whose name is not a valid path (for example upper case, in a shared container) is hidden and counted.
A listing shows folders first inside a page; the order across pages is the order of the storage.

**Make the files public, and only the files.**

- Set the anonymous access level of the container to **Blob**: anyone can read a blob when they have its
  URL. Never set **Container**: it lets anyone list all files. AdminKit lists and writes with its own
  credential.
- Turn on "Allow Blob anonymous access" for the storage account (it is off by default), or put a CDN
  in front of a private container.
- Blob storage cannot set `X-Content-Type-Options: nosniff`. Serve the files through a CDN or a custom
  domain that adds it, from an origin that is separate from your application.
- The identity of AdminKit needs the role Storage Blob Data Contributor on the container.
- Deleting a file keeps copies in browser and CDN caches until `Cache-Control` ends.

## Options

| Option | Default | Rule |
|---|---|---|
| `PublicBaseUrl` | none, required | Absolute `https` URL (`http` only for a loopback host), no query, fragment or user information. The URL of a file is this value plus its path |
| `MaxFileSize` | 25 MB | 1 byte to 100 MB. The browser sends the bytes through the Blazor circuit |
| `MaxFilesPerUpload` | 20 | 1 to 100 |
| `AllowedContentTypes` | every supported type except zip | See below |
| `CacheControl` | `public, max-age=86400` | Stored with each file |
| `PageSize` | 100 | 10 to 200 |
| `ThumbnailMaxSize` | 1 MB | The list shows an image inline up to this size |
| `TempDirectory` | system temp folder | The temporary copy of an upload |
| `MaxConcurrentUploads` | 4 | Uploads that run at the same time in the process |

### File types

The extension and the first bytes of a file must both match one row of the table. The content
type of the browser is never used.

| Extension | Content type |
|---|---|
| `png` `jpg` `jpeg` `gif` `webp` `avif` | `image/png`, `image/jpeg`, `image/gif`, `image/webp`, `image/avif` |
| `pdf` | `application/pdf`, stored as an attachment |
| `mp4` `webm` `mp3` | `video/mp4`, `video/webm`, `audio/mpeg` |
| `txt` `csv` `json` | text and JSON, stored as an attachment |
| `zip` | `application/zip`, stored as an attachment, **off by default** |

`AllowedContentTypes` can only narrow this list, or add `application/zip`. HTML, SVG, XML,
script and executable types are never allowed: the start fails when you list one. A file with
that content would run in the origin of the file server when someone opens the URL.

### Names

The admin gives a name; the module changes it to a safe one: ASCII letters, digits and `-`,
lower case, at most 80 characters, and the extension. `My Photo (1).PNG` becomes `my-photo-1.png`.
A name with no ASCII letters becomes `file`. A name that is taken gets `-2`, `-3`, and so on. An
upload never overwrites a file.

## Permissions

| Permission | Default roles | Allows |
|---|---|---|
| `files.view` | Admin, Manager | The page, the list, copy URL |
| `files.upload` | Admin | Upload, create a folder |
| `files.delete` | Admin | Delete a file, delete an empty folder |

Upload and delete are audited (`files.upload`, `files.delete`, `files.folder.create`,
`files.folder.delete`) with the final path. The audit has no file bytes and no original name.

## Serving the files

A public URL needs a server.

**Local store.** `UseAdminLocalFiles(requestPath, rootDirectory)` serves the directory. It sets
`X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none'; sandbox`, serves
only the types of the table, serves no directory listing, serves only regular files (a file, or a directory above it, that is a symbolic link or a reparse point gives 404), and returns 404 for a dot path (the
`.tmp` folder of the store). Give the process write access to the directory only.
The directory must be on a file system that supports exclusive create (every local file system
does; some network file systems do not).

**Security checklist for any store.**

- Serve the files from a **separate origin**: a storage domain, or a CDN host that is not a
  parent of your application's cookie domain.
- Add the two response headers of the next section at the CDN or the custom domain. Azure Blob and
  S3 cannot set them on an object.
- The server must allow anonymous reading of single files and must **not** allow anonymous listing.

### Response headers for S3 and Azure Blob

AdminKit gives out the permanent public URL (`PublicBaseUrl` plus the path). It makes no
pre-signed URL and no SAS, so it cannot add response overrides to a request. What it does store
on each object: the content type of the type table (never one from the browser) and
`Content-Disposition: attachment` for PDF, text, CSV, JSON and zip files. The storage service
sends the response, so `nosniff` and the sandbox CSP must come from the CDN or the custom domain.
Add these headers to every response of the file origin:

```text
X-Content-Type-Options: nosniff
Content-Security-Policy: default-src 'none'; sandbox
```

- **CloudFront** (S3): a response headers policy with a custom header
  `Content-Security-Policy` (`default-src 'none'; sandbox`, override on) and
  `ContentTypeOptions` (`Override: true`), attached to the cache behavior.
- **Azure Front Door** (Blob): a rule set with a rule that has no condition and two actions
  "Modify response header", operation "Overwrite", for the two headers above.
- **Cloudflare** (R2): a Transform Rule "Modify Response Header" that sets both headers.

A PDF that was stored before this change is served as `attachment` at once by the local store,
because the local store sets the disposition from the file extension when it serves the file.
The S3 and Azure Blob stores keep the disposition that they stored with each object. A PDF
uploaded before this change keeps `inline` until you upload it again or rewrite its metadata:

- **S3**: copy each PDF onto itself with the new metadata (this resets the other metadata, so
  add back any you set):
  `aws s3 cp s3://BUCKET/ s3://BUCKET/ --recursive --exclude "*" --include "*.pdf" --metadata-directive REPLACE --content-type application/pdf --content-disposition attachment`
- **Azure Blob**: set `x-ms-blob-content-disposition: attachment` on each blob (Set Blob Properties).
  The Azure CLI does this in one line:
  `az storage blob list -c CONTAINER --account-name ACCOUNT --query "[?ends_with(name, '.pdf')].name" -o tsv | xargs -I{} az storage blob update -c CONTAINER -n {} --account-name ACCOUNT --content-type application/pdf --content-disposition attachment --auth-mode login`

## S3, Cloudflare R2 and MinIO

Package `AdminKit.Files.S3` (it references `AWSSDK.S3` 4.0.14 or later 4.x and `AdminKit.Files` of the
same version). It stores the files in a bucket of AWS S3 or of an S3-compatible service.

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddFiles(o => o.PublicBaseUrl = "https://files.example.com")
    .UseS3(o =>
    {
        o.Bucket = "example-media";
        o.Region = "eu-west-1";   // no keys: the default AWS credential chain (role, environment, profile)
    });
```

| Option | Default | Rule |
|---|---|---|
| `Bucket` | none, required | The bucket must exist. The store does not create it |
| `ServiceUrl` | none (AWS S3) | The endpoint of R2 or MinIO. `https`, or `http` for a loopback or private host |
| `Region` | SDK chain | `auto` for R2. With a `ServiceUrl` and no region, `us-east-1` signs the requests |
| `AccessKey`, `SecretKey` | default chain | Both or neither. The store never logs them. Prefer the chain or a secret store over a literal in code |
| `ForcePathStyle` | false | Set `true` for MinIO |
| `ConditionalWrites` | true | See below |
| `KeyPrefix` | none | A folder in the bucket, lower case segments (`uploads`, `site/media`) |
| `Timeout` | 60 s | 1 s to 10 min, for each request |
| `MaxErrorRetry` | 3 | 0 to 10. The SDK retries transient errors only |
| `ClientFactory` | none | A ready `IAmazonS3` from the host. The store does not dispose it. The connection options above are then not used |

| Service | Settings |
|---|---|
| AWS S3 | `Bucket`, `Region`. Attach the policy of the next section to the bucket |
| Cloudflare R2 | `ServiceUrl = https://<account>.r2.cloudflarestorage.com`, `Region = "auto"`, an R2 API token as the keys. Make the bucket public with a custom domain, and use that domain in `PublicBaseUrl` |
| MinIO | `ServiceUrl`, `ForcePathStyle = true`, the keys of a user that can read, write, list and delete in the bucket |

**Create-only writes.** Each upload sends `If-None-Match: *`, so the service refuses a name that
exists, and two admins that upload one name at the same moment get one file and one refusal. The
module then picks the next free name. Each object carries a random upload id in its metadata
(`x-amz-meta-adminkit-upload`). When the SDK retries a put after a lost reply and gets "exists", the store
reads the id: the id of this call means the call created the file, so the result is success and no
duplicate appears. AWS S3, Cloudflare R2 and current MinIO support the header.
A service that rejects it answers `501`; the store then fails with a message that names the option.
Set `ConditionalWrites = false` for such a service. The store then checks with a `HEAD` request
before the upload. A service that **ignores** the header (no error, no check) is not detected
by the store: set `ConditionalWrites = false` when your service is one of them. With the
`HEAD` check, a name that exists is never overwritten by a later upload, but two uploads of one new
name at the exact same moment can overwrite each other. Enable bucket versioning if that matters.

**Public access.** The bucket must allow anonymous `s3:GetObject` and must not allow anonymous
`s3:ListBucket`. Block public ACLs. The admin lists with its own credential. The credential needs
`s3:GetObject`, `s3:PutObject`, `s3:DeleteObject` and `s3:ListBucket` on the bucket (and
`s3:GetObject` is also used for the existence check before a delete). Set `PublicBaseUrl` to the
public address of the bucket (or of a CDN in front of it) **plus** the `KeyPrefix`, for example
`https://files.example.com/site/media` for `KeyPrefix = "site/media"`.

**Behavior.**

- A folder is a key prefix. An empty folder is a zero-byte object `<folder>/.folder`. The list hides it.
- The list asks the service for one page for each call and keeps the order of the service
  inside a page: folders first, then files, by name. The content type of a listed file comes from its
  extension, because the list call does not return it. The stored object has the `Content-Type`,
  `Cache-Control` and (for text and JSON) `Content-Disposition` that the upload set.
- A key in the bucket or prefix that is not a valid path is skipped and counted, not an error.
- Delete of a missing file gives "not found" (a `HEAD` request tells it from a delete).
- An error does not carry the key, the bucket or a credential in its message.
- The SDK sends no checksum header that the service does not require (R2 and older MinIO refuse it).

## Image preview

The admin Content Security Policy allows images from the origin of `PublicBaseUrl` on the admin
pages (`IAdminModuleBuilder.AddImageSource`). A host CSP that is stricter can still block it.

## Upload size and the circuit

The browser sends the bytes to the server through the Blazor connection. In the tests, the default
hub options carry a file of 100 MB on a local connection. A slow network makes a large file slow,
and a proxy or a circuit time-out can end it. The default limit is 25 MB. A larger file needs a
direct upload, which this module does not have.

## Limits of this version

No rename, move, replace, search, tags or signed URLs. A folder is deleted only when it is empty.
SVG is not supported. Names that the module cannot manage (for example in a shared bucket) are
hidden from the list, and the page shows how many.
