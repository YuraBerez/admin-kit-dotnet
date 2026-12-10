using System.Net;
using AdminKit.Files;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;

namespace AdminKit.Files.S3;

/// <summary>
/// A file store over an S3 bucket. A path is the object key after the optional prefix. A folder is a
/// key prefix; an empty folder is a zero-byte marker object. An upload is create-only
/// (<c>If-None-Match: *</c>, or a HEAD check when the service does not support it).
/// </summary>
internal sealed partial class S3FileStore : IAdminFileStore, IDisposable
{
    private const string MarkerName = ".folder";
    private const string UploadIdMetadata = "adminkit-upload";

    private readonly IAmazonS3 _client;
    private readonly bool _ownsClient;
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly bool _conditionalWrites;
    private readonly ILogger _logger;

    public S3FileStore(IAmazonS3 client, bool ownsClient, string bucket, string prefix, bool conditionalWrites, ILogger logger)
    {
        _client = client;
        _ownsClient = ownsClient;
        _bucket = bucket;
        _prefix = prefix;
        _conditionalWrites = conditionalWrites;
        _logger = logger;
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    public async Task<AdminFilePage> ListAsync(AdminFilePath? folder, string? continuation, int pageSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        if (folder is { } given)
        {
            RequirePath(given);
        }

        var prefix = folder is { } f ? _prefix + f.Value + "/" : _prefix;
        var response = await GuardAsync(() => _client.ListObjectsV2Async(
            new ListObjectsV2Request { BucketName = _bucket, Prefix = prefix, Delimiter = "/", MaxKeys = pageSize, ContinuationToken = continuation },
            cancellationToken)).ConfigureAwait(false);

        var skipped = 0;
        var folders = new List<AdminFileEntry>();
        var files = new List<AdminFileEntry>();
        foreach (var common in response.CommonPrefixes ?? [])
        {
            var name = common[prefix.Length..].TrimEnd('/');
            if (AdminFilePath.IsValidSegment(name))
            {
                folders.Add(new AdminFileEntry(Join(folder, name), true, null, null, null));
            }
            else
            {
                skipped++;
            }
        }

        foreach (var item in response.S3Objects ?? [])
        {
            var name = item.Key[prefix.Length..];
            if (name.Length == 0 || name == MarkerName)
            {
                // The folder itself (a console placeholder) or its marker: not an entry, not counted.
                continue;
            }

            if (!AdminFilePath.IsValidSegment(name))
            {
                skipped++;
                continue;
            }

            var extension = Path.GetExtension(name).TrimStart('.');
            files.Add(new AdminFileEntry(
                Join(folder, name),
                false,
                item.Size,
                ContentTypeRules.ForExtension(extension)?.StoredContentType,
                item.LastModified is { } time ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null));
        }

        // Inside a page: folders first, then files, each by name. The order across pages is the order of the storage.
        folders.Sort(static (a, b) => string.CompareOrdinal(a.Path.Name, b.Path.Name));
        files.Sort(static (a, b) => string.CompareOrdinal(a.Path.Name, b.Path.Name));
        if (skipped > 0)
        {
            LogSkipped(skipped);
        }

        return new AdminFilePage([.. folders, .. files], response.IsTruncated == true ? response.NextContinuationToken : null, skipped);
    }

    public async Task<AdminFilePutOutcome> PutAsync(AdminFilePutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequirePath(request.Path);
        cancellationToken.ThrowIfCancellationRequested();
        var key = KeyOf(request.Path);
        return await GuardAsync(async () =>
        {
            // A random id in the object metadata tells "this call wrote it" from "another writer has the name":
            // an SDK retry after a lost reply meets the object that this call created.
            var uploadId = Guid.NewGuid().ToString("N");
            if (!_conditionalWrites && await ExistsAsync(key, cancellationToken).ConfigureAwait(false))
            {
                return AdminFilePutOutcome.AlreadyExists;
            }

            if (request.Content.CanSeek)
            {
                request.Content.Position = 0;
            }

            var put = new PutObjectRequest
            {
                BucketName = _bucket,
                Key = key,
                InputStream = request.Content,
                AutoCloseStream = false,
                ContentType = request.ContentType,
            };
            put.Metadata[UploadIdMetadata] = uploadId;
            put.Headers.CacheControl = request.CacheControl;
            put.Headers.ContentLength = request.Length;
            if (request.ContentDisposition is not null)
            {
                put.Headers.ContentDisposition = request.ContentDisposition;
            }

            if (_conditionalWrites)
            {
                put.IfNoneMatch = "*";
            }

            try
            {
                await _client.PutObjectAsync(put, cancellationToken).ConfigureAwait(false);
                return AdminFilePutOutcome.Created;
            }
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.PreconditionFailed
                || (e.StatusCode == HttpStatusCode.Conflict && e.ErrorCode == "ConditionalRequestConflict"))
            {
                // 412: the name exists. 409: another writer creates it right now. Either way the name is taken,
                // unless the object is the one that this call wrote and the SDK retried after a lost reply.
                return await WroteItAsync(key, uploadId, cancellationToken).ConfigureAwait(false)
                    ? AdminFilePutOutcome.Created
                    : AdminFilePutOutcome.AlreadyExists;
            }
            catch (AmazonS3Exception e) when (_conditionalWrites && e.StatusCode == HttpStatusCode.NotImplemented)
            {
                throw new AdminFileStoreException(
                    AdminFileStoreErrorKind.Invalid,
                    "The service does not support conditional writes. Set ConditionalWrites to false.",
                    e);
            }
        }).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(AdminFilePath path, CancellationToken cancellationToken)
    {
        RequirePath(path);
        cancellationToken.ThrowIfCancellationRequested();
        var key = KeyOf(path);
        return await GuardAsync(async () =>
        {
            // DeleteObject answers success for a missing key, so a HEAD request tells the two cases apart.
            if (!await ExistsAsync(key, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            await _client.DeleteObjectAsync(_bucket, key, cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    public async Task CreateFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        RequirePath(folder);
        cancellationToken.ThrowIfCancellationRequested();
        await GuardAsync(async () =>
        {
            if (await ExistsAsync(KeyOf(folder), cancellationToken).ConfigureAwait(false))
            {
                throw new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "A file has this name.");
            }

            // An empty marker. A second call writes the same empty object, so the call is idempotent.
            await _client.PutObjectAsync(
                new PutObjectRequest
                {
                    BucketName = _bucket,
                    Key = KeyOf(folder) + "/" + MarkerName,
                    ContentBody = string.Empty,
                    ContentType = "application/octet-stream",
                },
                cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    public async Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        RequirePath(folder);
        cancellationToken.ThrowIfCancellationRequested();
        var prefix = KeyOf(folder) + "/";
        return await GuardAsync(async () =>
        {
            var response = await _client.ListObjectsV2Async(
                new ListObjectsV2Request { BucketName = _bucket, Prefix = prefix, MaxKeys = 3 },
                cancellationToken).ConfigureAwait(false);
            var keys = (response.S3Objects ?? []).Select(o => o.Key).ToList();
            if (keys.Count == 0)
            {
                return AdminFileFolderDeleteOutcome.NotFound;
            }

            // Any key besides the marker and a console placeholder, also one that the listing skips, keeps the folder.
            var markers = new[] { prefix, prefix + MarkerName };
            if (keys.Any(k => !markers.Contains(k, StringComparer.Ordinal)))
            {
                return AdminFileFolderDeleteOutcome.NotEmpty;
            }

            foreach (var key in keys)
            {
                await _client.DeleteObjectAsync(_bucket, key, cancellationToken).ConfigureAwait(false);
            }

            return AdminFileFolderDeleteOutcome.Deleted;
        }).ConfigureAwait(false);
    }

    private static AdminFilePath Join(AdminFilePath? folder, string name) =>
        AdminFilePath.Parse(folder is { } f ? $"{f.Value}/{name}" : name);

    private static void RequirePath(AdminFilePath path)
    {
        if (path.IsEmpty || !AdminFilePath.TryParse(path.Value, out _))
        {
            throw new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "The path is not valid.");
        }
    }

    private string KeyOf(AdminFilePath path) => _prefix + path.Value;

    private async Task<bool> WroteItAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        try
        {
            var metadata = await _client.GetObjectMetadataAsync(_bucket, key, cancellationToken).ConfigureAwait(false);
            return string.Equals(metadata.Metadata[UploadIdMetadata], uploadId, StringComparison.Ordinal);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    private async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await _client.GetObjectMetadataAsync(_bucket, key, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    private static async Task GuardAsync(Func<Task> work) => await GuardAsync(async () =>
    {
        await work().ConfigureAwait(false);
        return true;
    }).ConfigureAwait(false);

    // Maps an SDK failure to the port's exception. The message holds no key, no bucket and no secret; the cause stays inside.
    private static async Task<T> GuardAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (AmazonS3Exception e)
        {
            throw e.StatusCode switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new AdminFileStoreException(AdminFileStoreErrorKind.AccessDenied, "The file store refused access.", e),
                HttpStatusCode.NotFound => new AdminFileStoreException(AdminFileStoreErrorKind.NotFound, "The bucket was not found.", e),
                HttpStatusCode.BadRequest => new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "The file store refused the request.", e),
                _ => new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "The file store failed.", e),
            };
        }
        catch (Exception e) when (e is AmazonClientException or HttpRequestException or IOException)
        {
            throw new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "The file store failed.", e);
        }
        catch (TaskCanceledException e) when (e.InnerException is TimeoutException)
        {
            throw new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "The file store timed out.", e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} keys in the S3 folder are hidden because their names are not supported.")]
    private partial void LogSkipped(int count);
}
