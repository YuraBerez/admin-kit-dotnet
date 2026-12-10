using System.Net;
using System.Text.RegularExpressions;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace AdminKit.Files.AzureBlob;

/// <summary>
/// A file store over one blob container. A path is a blob name below the optional key prefix. A
/// folder is a name prefix; an empty folder is the marker blob <c>&lt;folder&gt;/.folder</c> (a name
/// that <see cref="AdminFilePath"/> never accepts, so a file cannot clash with it). A write is
/// create-only: <c>If-None-Match: *</c>.
/// </summary>
internal sealed partial class AzureBlobFileStore : IAdminFileStore, IDisposable
{
    private const string MarkerName = ".folder";
    private const string UploadIdKey = "adminkitupload";

    private readonly BlobContainerClient _container;
    private readonly string _prefix;
    private readonly bool _createContainer;
    private readonly SemaphoreSlim _createGate = new(1, 1);
    private volatile bool _containerReady;

    public AzureBlobFileStore(BlobContainerClient container, string? keyPrefix, bool createContainer)
    {
        _container = container;
        _prefix = string.IsNullOrEmpty(keyPrefix) ? string.Empty : keyPrefix + "/";
        _createContainer = createContainer;
        _containerReady = !createContainer;
    }

    public static AzureBlobFileStore Create(AdminAzureBlobFilesOptions options, IServiceProvider services)
    {
        BlobContainerClient container;
        if (options.ContainerClientFactory is { } factory)
        {
            container = factory(services);
        }
        else
        {
            var clientOptions = new BlobClientOptions();
            clientOptions.Retry.Mode = RetryMode.Exponential;
            clientOptions.Retry.MaxRetries = options.MaxRetries;
            clientOptions.Retry.NetworkTimeout = options.NetworkTimeout;
            container = options.ConnectionString is { Length: > 0 } connection
                ? new BlobContainerClient(connection, options.Container, clientOptions)
                : new BlobContainerClient(new Uri(options.ServiceUri!, options.Container!), options.Credential, clientOptions);
        }

        return new AzureBlobFileStore(container, options.KeyPrefix, options.CreateContainerIfMissing);
    }

    /// <summary>The problems of the options. No message holds a secret.</summary>
    public static IEnumerable<string> Validate(AdminAzureBlobFilesOptions options)
    {
        var errors = new List<string>();
        var ways = (options.ConnectionString is { Length: > 0 } ? 1 : 0) + (options.ServiceUri is not null ? 1 : 0) + (options.ContainerClientFactory is not null ? 1 : 0);
        if (ways != 1)
        {
            errors.Add("Set exactly one of ConnectionString, ServiceUri (with Credential) and ContainerClientFactory.");
        }

        if (options.ContainerClientFactory is null && (options.Container is null || !ContainerName().IsMatch(options.Container)))
        {
            errors.Add("Container must be 3 to 63 lower-case letters, digits and hyphens, with no leading, trailing or double hyphen.");
        }

        if (options.ServiceUri is { Query.Length: > 0 })
        {
            errors.Add("ServiceUri must not have a query string (a SAS token is not supported). Use a Credential, or a ConnectionString.");
        }

        if (options.ServiceUri is { } uri && (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback) || options.Credential is null))
        {
            errors.Add("ServiceUri must be an absolute https URI, and needs a Credential.");
        }

        if (options.KeyPrefix is { Length: > 0 } prefix && !AdminFilePath.TryParse(prefix, out _))
        {
            errors.Add("KeyPrefix must be a path of lower-case segments, for example 'media/uploads'.");
        }

        if (options.MaxRetries is < 0 or > 10)
        {
            errors.Add("MaxRetries must be between 0 and 10.");
        }

        if (options.NetworkTimeout < TimeSpan.FromSeconds(1) || options.NetworkTimeout > TimeSpan.FromMinutes(30))
        {
            errors.Add("NetworkTimeout must be between 1 second and 30 minutes.");
        }

        return errors;
    }

    public void Dispose() => _createGate.Dispose();

    public async Task<AdminFilePage> ListAsync(AdminFilePath? folder, string? continuation, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        return await CallAsync(async () =>
        {
            await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
            var prefix = _prefix + (folder is { } f ? f.Value + "/" : string.Empty);
            var pages = _container.GetBlobsByHierarchyAsync(BlobTraits.None, BlobStates.None, delimiter: "/", prefix: prefix, cancellationToken: cancellationToken).AsPages(continuation, pageSize);
            var folders = new List<AdminFileEntry>();
            var files = new List<AdminFileEntry>();
            var skipped = 0;
            string? next = null;
            await foreach (var page in pages.ConfigureAwait(false))
            {
                foreach (var item in page.Values)
                {
                    if (item.IsPrefix)
                    {
                        var name = item.Prefix[prefix.Length..].TrimEnd('/');
                        if (TryPath(folder, name) is { } path)
                        {
                            folders.Add(new AdminFileEntry(path, true, null, null, null));
                        }
                        else
                        {
                            skipped++;
                        }

                        continue;
                    }

                    var blobName = item.Blob.Name[prefix.Length..];
                    if (blobName == MarkerName)
                    {
                        continue;
                    }

                    if (TryPath(folder, blobName) is { } file)
                    {
                        var properties = item.Blob.Properties;
                        files.Add(new AdminFileEntry(file, false, properties.ContentLength, properties.ContentType, properties.LastModified));
                    }
                    else
                    {
                        skipped++;
                    }
                }

                next = page.ContinuationToken;
                break;
            }

            // Within a page: folders first, then files, each by name. The storage orders a hierarchy
            // listing by name only, so the order across pages is the storage order.
            folders.Sort(static (a, b) => string.CompareOrdinal(a.Path.Name, b.Path.Name));
            files.Sort(static (a, b) => string.CompareOrdinal(a.Path.Name, b.Path.Name));
            return new AdminFilePage([.. folders, .. files], string.IsNullOrEmpty(next) ? null : next, skipped);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminFilePutOutcome> PutAsync(AdminFilePutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(request.Path);
        return await CallAsync(async () =>
        {
            await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
            if (request.Content.CanSeek)
            {
                request.Content.Position = 0;
            }

            var options = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = request.ContentType, CacheControl = request.CacheControl, ContentDisposition = request.ContentDisposition },
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
            };
            // The SDK retries a call whose reply was lost. The retry then finds the blob that this very call
            // wrote and gets "already exists". The upload ID in the metadata tells that case from a real clash.
            var uploadId = Guid.NewGuid().ToString("N");
            options.Metadata = new Dictionary<string, string> { [UploadIdKey] = uploadId };
            var blob = _container.GetBlobClient(Key(request.Path));
            try
            {
                await blob.UploadAsync(request.Content, options, cancellationToken).ConfigureAwait(false);
                return AdminFilePutOutcome.Created;
            }
            catch (RequestFailedException e) when (e.Status == (int)HttpStatusCode.PreconditionFailed || e.ErrorCode == BlobErrorCode.BlobAlreadyExists || e.ErrorCode == BlobErrorCode.ConditionNotMet)
            {
                return await WroteItselfAsync(blob, uploadId, cancellationToken).ConfigureAwait(false)
                    ? AdminFilePutOutcome.Created
                    : AdminFilePutOutcome.AlreadyExists;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> WroteItselfAsync(BlobClient blob, string uploadId, CancellationToken cancellationToken)
    {
        try
        {
            var properties = (await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
            return properties.Metadata.TryGetValue(UploadIdKey, out var existing) && string.Equals(existing, uploadId, StringComparison.Ordinal);
        }
        catch (RequestFailedException e) when (e.Status == (int)HttpStatusCode.NotFound)
        {
            // Deleted between the two calls: it was not ours.
            return false;
        }
    }

    public async Task<bool> DeleteAsync(AdminFilePath path, CancellationToken cancellationToken)
    {
        Require(path);
        return await CallAsync(async () =>
        {
            await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
            return (await _container.GetBlobClient(Key(path)).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        Require(folder);
        await CallAsync(async () =>
        {
            await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
            var options = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/octet-stream" },
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
            };
            try
            {
                await _container.GetBlobClient(Key(folder) + "/" + MarkerName).UploadAsync(BinaryData.Empty, options, cancellationToken).ConfigureAwait(false);
            }
            catch (RequestFailedException e) when (e.Status == (int)HttpStatusCode.PreconditionFailed || e.ErrorCode == BlobErrorCode.BlobAlreadyExists)
            {
                // The folder exists already: not an error.
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        Require(folder);
        return await CallAsync(async () =>
        {
            await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
            var prefix = Key(folder) + "/";
            var marker = false;
            await foreach (var blob in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix: prefix, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                if (blob.Name == prefix + MarkerName)
                {
                    marker = true;
                    continue;
                }

                // Any other blob, also one with a name that the listing skips, keeps the folder.
                return AdminFileFolderDeleteOutcome.NotEmpty;
            }

            if (!marker)
            {
                return AdminFileFolderDeleteOutcome.NotFound;
            }

            await _container.GetBlobClient(prefix + MarkerName).DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return AdminFileFolderDeleteOutcome.Deleted;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void Require(AdminFilePath path)
    {
        if (path.IsEmpty || !AdminFilePath.TryParse(path.Value, out _))
        {
            throw new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "The path is not valid.");
        }
    }

    private static AdminFilePath? TryPath(AdminFilePath? folder, string name) =>
        AdminFilePath.TryParse(folder is { } f ? $"{f.Value}/{name}" : name, out var path) ? path : null;

    private string Key(AdminFilePath path) => _prefix + path.Value;

    private async Task EnsureContainerAsync(CancellationToken cancellationToken)
    {
        if (_containerReady)
        {
            return;
        }

        await _createGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_containerReady)
            {
                await _container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken).ConfigureAwait(false);
                _containerReady = true;
            }
        }
        finally
        {
            _createGate.Release();
        }
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (RequestFailedException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw Map(e);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is HttpRequestException or IOException or TaskCanceledException or TimeoutException or AggregateException)
        {
            // A caller cancel is an OperationCanceledException with a canceled token; the SDK time-out is not.
            throw new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "The file store is not reachable.", e);
        }
    }

    private static AdminFileStoreException Map(RequestFailedException e) => e.Status switch
    {
        401 or 403 => new AdminFileStoreException(AdminFileStoreErrorKind.AccessDenied, "The file store refused access.", e),
        404 when e.ErrorCode == BlobErrorCode.ContainerNotFound => new AdminFileStoreException(AdminFileStoreErrorKind.NotFound, "The container does not exist.", e),
        >= 400 and < 500 and not 408 and not 429 => new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "The file store refused the request.", e),
        _ => new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "The file store failed.", e),
    };

    [GeneratedRegex("^(?!.*--)[a-z0-9](?:[a-z0-9-]{1,61})[a-z0-9]$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ContainerName();
}
