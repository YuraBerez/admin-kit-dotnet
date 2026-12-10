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
builder.Services.AddAdminKit(o => o.UseNpgsql(connectionString))
    .AddAdminFiles(o => o.PublicBaseUrl = "https://example.com/uploads")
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
| Azure Blob Storage | `AdminKit.Files.AzureBlob` (next release) | `UseAzureBlob` |
| S3-compatible (AWS S3, R2, MinIO) | `AdminKit.Files.S3` (next release) | `UseS3` |

You can write your own store: implement `IAdminFileStore` and register it with
`AdminFilesBuilder.UseStore`. The store never overwrites a file and has no rename.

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
| `pdf` | `application/pdf` |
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
- Set `X-Content-Type-Options: nosniff` at the CDN or the custom domain. Azure Blob and S3 cannot
  set it on an object.
- The server must allow anonymous reading of single files and must **not** allow anonymous listing.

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
