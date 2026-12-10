namespace AdminKit.Files;

/// <summary>Builds the permanent public URL of a path: the base URL plus the path (never stored).</summary>
internal static class PublicUrlBuilder
{
    /// <summary>The base URL without a trailing slash, or null when <paramref name="value"/> is not valid (plan, 4.1).</summary>
    public static string? NormalizeBase(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        var secure = uri.Scheme == Uri.UriSchemeHttps;
        if ((!secure && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0 || uri.Host.Length == 0)
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    public static string Build(string normalizedBase, AdminFilePath path) =>
        normalizedBase + "/" + string.Join('/', path.Segments.Select(Uri.EscapeDataString));
}
