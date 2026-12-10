using AdminKit.Files.S3;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit;

/// <summary>Adds the S3 store to <see cref="AdminFilesBuilder"/>.</summary>
public static class AdminFilesBuilderS3Extensions
{
    /// <summary>
    /// Stores the files in an S3 bucket: AWS S3, Cloudflare R2, MinIO or another S3-compatible service.
    /// </summary>
    /// <param name="builder">The Files builder.</param>
    /// <param name="configure">Sets the <see cref="AdminS3FilesOptions"/>.</param>
    /// <returns>The builder.</returns>
    public static AdminFilesBuilder UseS3(this AdminFilesBuilder builder, Action<AdminS3FilesOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AdminS3FilesOptions();
        configure(options);
        return builder.UseStore(
            "S3",
            services => Create(options, services),
            () => S3FilesOptionsCheck.Validate(options));
    }

    private static S3FileStore Create(AdminS3FilesOptions options, IServiceProvider services)
    {
        S3FilesOptionsCheck.TryNormalizePrefix(options.KeyPrefix, out var prefix);
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<S3FileStore>()
            ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<S3FileStore>.Instance;
        var owns = options.ClientFactory is null;
        var client = options.ClientFactory?.Invoke(services) ?? CreateClient(options);
        return new S3FileStore(client, owns, options.Bucket ?? string.Empty, prefix, options.ConditionalWrites, logger);
    }

    private static AmazonS3Client CreateClient(AdminS3FilesOptions options)
    {
        var config = new AmazonS3Config
        {
            ForcePathStyle = options.ForcePathStyle,
            Timeout = options.Timeout,
            MaxErrorRetry = options.MaxErrorRetry,
            // The SDK default adds checksum headers that R2 and older MinIO do not accept.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        if (!string.IsNullOrEmpty(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;
            config.AuthenticationRegion = string.IsNullOrEmpty(options.Region) ? "us-east-1" : options.Region;
        }
        else if (!string.IsNullOrEmpty(options.Region))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }

        return string.IsNullOrEmpty(options.AccessKey)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), config);
    }
}
