using System.Buffers;
using Microsoft.Extensions.Logging;

namespace AdminKit.Files;

/// <summary>
/// The only path from the page to the store. Every method checks its permission first, validates
/// the input, and audits a write with <see cref="IAdminAuditLog.WriteAroundAsync{T}(AdminAuditEntry, Func{CancellationToken, Task{T}}, Func{T, AdminAuditResult}, CancellationToken)"/>
/// (the store call is outside the AdminKit transaction). It uses no database type.
/// </summary>
internal sealed partial class FilesService(
    IAdminAuthorization access,
    IAdminUnitOfWork unitOfWork,
    IAdminAuditLog audit,
    IAdminFileStore store,
    FilesSettings settings,
    ILogger<FilesService> logger)
{
    private const int CopyBufferSize = 64 * 1024;
    private const int RandomAttempts = 3;

    public FilesSettings Settings => settings;

    /// <summary>Lists a folder (<c>files.view</c>).</summary>
    public async Task<FileListing> ListAsync(AdminFilePath? folder, string? continuation, CancellationToken cancellationToken)
    {
        await access.EnsurePermissionAsync(FilesPermissions.View, cancellationToken).ConfigureAwait(false);
        var page = await CallStoreAsync(() => store.ListAsync(folder, continuation, settings.PageSize, cancellationToken)).ConfigureAwait(false);
        if (page.SkippedCount > 0)
        {
            LogSkipped(logger, page.SkippedCount);
        }

        var items = page.Entries.Select(e => new FileItem(e, e.IsFolder ? null : UrlOf(e.Path), ShowThumbnail(e))).ToList();
        return new FileListing(items, page.Continuation, page.SkippedCount);
    }

    /// <summary>The public URL of a path.</summary>
    public string UrlOf(AdminFilePath path) => PublicUrlBuilder.Build(settings.PublicBaseUrl!, path);

    /// <summary>
    /// Uploads one file (<c>files.upload</c>). The bytes are copied to a temp file (the size is counted, not
    /// trusted), checked against the extension, then written create-only with a free name.
    /// </summary>
    /// <param name="folder">The target folder, or null for the root.</param>
    /// <param name="browserName">The name from the browser; it is normalized.</param>
    /// <param name="open">Opens the stream of the browser file. An <see cref="IOException"/> here means "too large".</param>
    /// <param name="progress">Gets the number of bytes read so far.</param>
    /// <param name="cancellationToken">Cancels the upload.</param>
    public async Task<UploadResult> UploadAsync(AdminFilePath? folder, string browserName, Func<Stream> open, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(open);
        await EnsureWriteAsync(FilesPermissions.Upload, cancellationToken).ConfigureAwait(false);

        var name = NameNormalizer.NormalizeFile(browserName) ?? throw new FilesException(FilesError.TypeNotAllowed);
        var rule = ContentTypeRules.ForExtension(name.Extension);
        if (rule is null || !settings.AllowedRules.Contains(rule))
        {
            throw new FilesException(FilesError.TypeNotAllowed);
        }

        await settings.UploadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var tempPath = Path.Combine(settings.TempFolder, "adminkit-upload-" + Guid.NewGuid().ToString("N"));
            var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, CopyBufferSize, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await using (temp.ConfigureAwait(false))
            {
                var (length, head) = await SpoolAsync(open, temp, progress, cancellationToken).ConfigureAwait(false);
                if (!rule.Matches(head.AsSpan(), length > ContentTypeRules.HeadSize))
                {
                    throw new FilesException(FilesError.ContentMismatch);
                }

                return await StoreAsync(folder, name, rule, temp, length, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            settings.UploadGate.Release();
        }
    }

    /// <summary>Creates a folder (<c>files.upload</c>). The name is normalized; an existing folder is not an error.</summary>
    public async Task<AdminFilePath> CreateFolderAsync(AdminFilePath? parent, string name, CancellationToken cancellationToken)
    {
        await EnsureWriteAsync(FilesPermissions.Upload, cancellationToken).ConfigureAwait(false);
        var path = Combine(parent, NameNormalizer.NormalizeFolder(name));
        var entry = new AdminAuditEntry("files.folder.create", "folder", path.Value);
        await AuditedAsync(entry, ct => CallStoreAsync(async () =>
        {
            await store.CreateFolderAsync(path, ct).ConfigureAwait(false);
            return true;
        }), _ => AdminAuditResult.Succeeded(), cancellationToken).ConfigureAwait(false);
        return path;
    }

    /// <summary>Deletes a file (<c>files.delete</c>). Returns false when the file was already gone.</summary>
    public async Task<bool> DeleteFileAsync(AdminFileEntry file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        await EnsureWriteAsync(FilesPermissions.Delete, cancellationToken).ConfigureAwait(false);
        if (file.IsFolder)
        {
            throw new FilesException(FilesError.Invalid);
        }

        var entry = new AdminAuditEntry("files.delete", "file", file.Path.Value, Before: new { size = file.Size, contentType = file.ContentType });
        return await AuditedAsync(
            entry,
            ct => CallStoreAsync(() => store.DeleteAsync(file.Path, ct)),
            deleted => deleted ? AdminAuditResult.Succeeded() : AdminAuditResult.Failed("not_found"),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes an empty folder (<c>files.delete</c>).</summary>
    public async Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        await EnsureWriteAsync(FilesPermissions.Delete, cancellationToken).ConfigureAwait(false);
        var entry = new AdminAuditEntry("files.folder.delete", "folder", folder.Value);
        return await AuditedAsync(
            entry,
            ct => CallStoreAsync(() => store.DeleteFolderAsync(folder, ct)),
            outcome => outcome switch
            {
                AdminFileFolderDeleteOutcome.Deleted => AdminAuditResult.Succeeded(),
                AdminFileFolderDeleteOutcome.NotFound => AdminAuditResult.Failed("not_found"),
                _ => AdminAuditResult.Failed("not_empty"),
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<(long Length, byte[] Head)> SpoolAsync(Func<Stream> open, FileStream temp, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        Stream source;
        try
        {
            source = open();
        }
        catch (IOException e)
        {
            throw new FilesException(FilesError.TooLarge, e);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        var head = new byte[ContentTypeRules.HeadSize];
        var headLength = 0;
        long total = 0;
        try
        {
            await using (source.ConfigureAwait(false))
            {
                int read;
                while ((read = await ReadAsync(source, buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > settings.MaxFileSize)
                    {
                        throw new FilesException(FilesError.TooLarge);
                    }

                    if (headLength < head.Length)
                    {
                        var take = Math.Min(read, head.Length - headLength);
                        buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLength));
                        headLength += take;
                    }

                    await temp.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report(total);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        await temp.FlushAsync(cancellationToken).ConfigureAwait(false);
        return (total, head[..headLength]);
    }

    private static async Task<int> ReadAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await source.ReadAsync(buffer.AsMemory(0, CopyBufferSize), cancellationToken).ConfigureAwait(false);
        }
        catch (IOException e)
        {
            throw new FilesException(FilesError.UploadInterrupted, e);
        }
    }

    private async Task<UploadResult> StoreAsync(AdminFilePath? folder, NormalizedName name, FileTypeRule rule, FileStream temp, long length, CancellationToken cancellationToken)
    {
        var entry = new AdminAuditEntry("files.upload", "file", null, After: new { size = length, contentType = rule.StoredContentType });
        var created = await AuditedAsync(
            entry,
            ct => PutWithFreeNameAsync(folder, name, rule, temp, length, ct),
            path => path is { } p
                ? AdminAuditResult.Created(p.Value, new { size = length, contentType = rule.StoredContentType })
                : AdminAuditResult.Failed("name_taken"),
            cancellationToken).ConfigureAwait(false);
        return created is { } path
            ? new UploadResult(path, UrlOf(path), length, rule.StoredContentType)
            : throw new FilesException(FilesError.NameTaken);
    }

    // Tries the plain name, then -2 to -20, then random suffixes. A store never overwrites.
    private async Task<AdminFilePath?> PutWithFreeNameAsync(AdminFilePath? folder, NormalizedName name, FileTypeRule rule, FileStream temp, long length, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= NameNormalizer.MaxNumberedAttempt + RandomAttempts; attempt++)
        {
            var path = Combine(folder, name.Candidate(attempt));
            temp.Position = 0;
            var request = new AdminFilePutRequest(path, temp, length, rule.StoredContentType, settings.CacheControl, rule.Attachment ? "attachment" : null);
            var outcome = await CallStoreAsync(() => store.PutAsync(request, cancellationToken)).ConfigureAwait(false);
            if (outcome == AdminFilePutOutcome.Created)
            {
                return path;
            }
        }

        return null;
    }

    private static AdminFilePath Combine(AdminFilePath? folder, string segment)
    {
        var text = folder is { } f ? $"{f.Value}/{segment}" : segment;
        return AdminFilePath.TryParse(text, out var path) ? path : throw new FilesException(FilesError.Invalid);
    }

    private bool ShowThumbnail(AdminFileEntry entry) =>
        !entry.IsFolder
        && entry.Size is { } size && size <= settings.ThumbnailMaxSize
        && ContentTypeRules.ForExtension(Path.GetExtension(entry.Path.Name).TrimStart('.'))?.IsImage == true;

    // The permission check reads the database in a short unit (no cache), as the other write services do;
    // the unit ends before the audited call (WriteAroundAsync needs no active unit).
    private async Task EnsureWriteAsync(string permission, CancellationToken cancellationToken) =>
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await access.EnsurePermissionAsync(FilesPermissions.View, ct).ConfigureAwait(false);
                await access.EnsurePermissionAsync(permission, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

    private async Task<T> AuditedAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, Func<T, AdminAuditResult> result, CancellationToken cancellationToken)
    {
        try
        {
            return await audit.WriteAroundAsync(entry, operation, result, cancellationToken).ConfigureAwait(false);
        }
        catch (FilesException)
        {
            throw;
        }
    }

    private async Task<T> CallStoreAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AdminFileStoreException e)
        {
            LogStoreFailure(logger, e, e.Kind);
            throw new FilesException(e.Kind switch
            {
                AdminFileStoreErrorKind.AccessDenied => FilesError.AccessDenied,
                AdminFileStoreErrorKind.NotFound => FilesError.NotFound,
                AdminFileStoreErrorKind.Invalid => FilesError.Invalid,
                _ => FilesError.Unavailable,
            }, e);
        }
    }

    [LoggerMessage(EventId = 1300, Level = LogLevel.Warning, Message = "The file store failed ({Kind}).")]
    private static partial void LogStoreFailure(ILogger logger, Exception exception, AdminFileStoreErrorKind kind);

    [LoggerMessage(EventId = 1301, Level = LogLevel.Warning, Message = "The file store skipped {Count} entries whose names are not supported.")]
    private static partial void LogSkipped(ILogger logger, int count);
}
