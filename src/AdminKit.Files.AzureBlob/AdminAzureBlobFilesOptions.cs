using Azure.Core;
using Azure.Storage.Blobs;

namespace AdminKit;

/// <summary>
/// The options of the Azure Blob Storage file store. Give exactly one way to reach the container:
/// <see cref="ConnectionString"/>, <see cref="ServiceUri"/> (with <see cref="Credential"/>), or
/// <see cref="ContainerClientFactory"/>.
/// </summary>
/// <remarks>
/// For the public URLs, the container needs anonymous read access at the level <b>Blob</b> (never
/// <b>Container</b>, which lets anyone list the files), or a CDN in front of it. AdminKit lists and
/// writes with its own credential.
/// </remarks>
public sealed class AdminAzureBlobFilesOptions
{
    /// <summary>The name of the container. 3 to 63 lower-case letters, digits and hyphens. Required.</summary>
    public string? Container { get; set; }

    /// <summary>A storage account connection string. A secret: keep it out of the source code.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>The service URI of the account, for example <c>https://example.blob.core.windows.net</c>. Use it with <see cref="Credential"/>.</summary>
    public Uri? ServiceUri { get; set; }

    /// <summary>The credential for <see cref="ServiceUri"/>, for example a managed identity credential. Required with <see cref="ServiceUri"/>.</summary>
    public TokenCredential? Credential { get; set; }

    /// <summary>Creates the client of a container that the host configured itself (for example from its own client). The client must use explicit retry and time-out options.</summary>
    public Func<IServiceProvider, BlobContainerClient>? ContainerClientFactory { get; set; }

    /// <summary>
    /// A folder inside the container that holds all the files, for example <c>media/uploads</c>. It is
    /// not part of the public path, so <c>PublicBaseUrl</c> must point to it. Optional.
    /// </summary>
    public string? KeyPrefix { get; set; }

    /// <summary>Creates the container (without public access) when it does not exist. The default is false, because the access level is a decision of the host.</summary>
    public bool CreateContainerIfMissing { get; set; }

    /// <summary>The time limit of one network call to the storage. The default is 2 minutes.</summary>
    public TimeSpan NetworkTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The number of retries of a call that failed for a transient reason. The default is 3.</summary>
    public int MaxRetries { get; set; } = 3;
}
