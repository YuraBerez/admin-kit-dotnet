using System.Net;

namespace AdminKit.Files.S3;

/// <summary>The start checks of <see cref="AdminS3FilesOptions"/>.</summary>
internal static class S3FilesOptionsCheck
{
    private static readonly TimeSpan minTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan maxTimeout = TimeSpan.FromMinutes(10);

    /// <summary>The problems of the options, or none.</summary>
    public static IEnumerable<string> Validate(AdminS3FilesOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Bucket) || options.Bucket.Contains('/', StringComparison.Ordinal))
        {
            yield return "Bucket is required and must be a bucket name, with no '/'.";
        }

        if (!string.IsNullOrEmpty(options.KeyPrefix) && !TryNormalizePrefix(options.KeyPrefix, out _))
        {
            yield return "KeyPrefix must be a folder path of lower case segments, for example 'uploads' or 'site/media'.";
        }

        if (options.Timeout < minTimeout || options.Timeout > maxTimeout)
        {
            yield return "Timeout must be between 1 second and 10 minutes.";
        }

        if (options.MaxErrorRetry is < 0 or > 10)
        {
            yield return "MaxErrorRetry must be between 0 and 10.";
        }

        if (options.ClientFactory is not null)
        {
            yield break;
        }

        if (string.IsNullOrEmpty(options.AccessKey) != string.IsNullOrEmpty(options.SecretKey))
        {
            yield return "AccessKey and SecretKey must be set together, or both left empty to use the default credential chain.";
        }

        if (!string.IsNullOrEmpty(options.ServiceUrl) && !IsValidServiceUrl(options.ServiceUrl))
        {
            yield return "ServiceUrl must be an absolute https URL (http only for a loopback or private host) with no user information, query or fragment.";
        }
    }

    /// <summary>Gives the prefix as the start of a key: empty, or a path with a trailing '/'.</summary>
    public static bool TryNormalizePrefix(string? prefix, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(prefix))
        {
            return true;
        }

        var trimmed = prefix.TrimEnd('/');
        if (!AdminFilePath.TryParse(trimmed, out var path))
        {
            return false;
        }

        normalized = path.Value + "/";
        return true;
    }

    private static bool IsValidServiceUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || IsPrivateHost(uri));
    }

    // A test service in a container or on a private network has no certificate.
    private static bool IsPrivateHost(Uri uri) =>
        IPAddress.TryParse(uri.Host, out var ip)
            ? ip.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..]
            : !uri.Host.Contains('.', StringComparison.Ordinal);
}
