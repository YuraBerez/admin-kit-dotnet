using Amazon.S3;

namespace AdminKit;

/// <summary>
/// The options of the S3 file store. The store works with AWS S3 and with S3-compatible services such
/// as Cloudflare R2 and MinIO. All values are checked when the host starts, and all problems are
/// reported together. The start does not call the network.
/// </summary>
public sealed class AdminS3FilesOptions
{
    /// <summary>The name of the bucket. Required. The bucket must exist: the store does not create it.</summary>
    public string? Bucket { get; set; }

    /// <summary>
    /// The endpoint of an S3-compatible service, for example the Cloudflare R2 account endpoint or a
    /// MinIO address. Leave it empty for AWS S3. An absolute <c>https</c> URL (<c>http</c> only for a
    /// loopback or private test host), with no user information, query or fragment.
    /// </summary>
    public string? ServiceUrl { get; set; }

    /// <summary>
    /// The region, for example <c>eu-west-1</c>. For Cloudflare R2 use <c>auto</c>. When it is empty and
    /// <see cref="ServiceUrl"/> is empty, the default region chain of the AWS SDK decides. When it is
    /// empty and <see cref="ServiceUrl"/> is set, <c>us-east-1</c> signs the requests.
    /// </summary>
    public string? Region { get; set; }

    /// <summary>
    /// The access key. Set it with <see cref="SecretKey"/>, or set neither to use the default
    /// credential chain of the AWS SDK (environment, shared profile, role). The store never logs
    /// either value.
    /// </summary>
    public string? AccessKey { get; set; }

    /// <summary>The secret key. See <see cref="AccessKey"/>. The store never logs it.</summary>
    public string? SecretKey { get; set; }

    /// <summary>
    /// Puts the bucket name in the path of the request instead of the host name. Set it to
    /// <see langword="true"/> for MinIO. The default is <see langword="false"/>.
    /// </summary>
    public bool ForcePathStyle { get; set; }

    /// <summary>
    /// Uses the <c>If-None-Match: *</c> header on every upload, so the service refuses an upload to a name
    /// that exists. The default is <see langword="true"/>. AWS S3, Cloudflare R2 and current MinIO
    /// support it. Set it to <see langword="false"/> for a service that rejects the header or ignores it.
    /// The store then checks with a HEAD request before the upload; two uploads of one name at the same
    /// moment can then overwrite each other.
    /// </summary>
    public bool ConditionalWrites { get; set; } = true;

    /// <summary>
    /// A folder inside the bucket where the module keeps its files, for example <c>uploads</c> or
    /// <c>site/media</c>. Lower case segments as in a file path. The public base URL of the module must
    /// then point to this folder. Empty: the root of the bucket.
    /// </summary>
    public string? KeyPrefix { get; set; }

    /// <summary>The time limit of one request to the service: 1 second to 10 minutes. The default is 60 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The most retries of a request that failed with a transient error: 0 to 10. The default is 3.</summary>
    public int MaxErrorRetry { get; set; } = 3;

    /// <summary>
    /// Supplies a ready client, for example one from the host's own AWS setup. When it is set, the store
    /// does not dispose the client, and <see cref="ServiceUrl"/>, <see cref="Region"/>,
    /// <see cref="AccessKey"/>, <see cref="SecretKey"/>, <see cref="ForcePathStyle"/>,
    /// <see cref="Timeout"/> and <see cref="MaxErrorRetry"/> are not used. Set the timeout and the
    /// retries on the client.
    /// </summary>
    public Func<IServiceProvider, IAmazonS3>? ClientFactory { get; set; }
}
