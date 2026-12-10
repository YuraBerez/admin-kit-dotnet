namespace AdminKit;

/// <summary>
/// The options of the Files module. All values are checked when the host starts, and all problems
/// are reported together.
/// </summary>
public sealed class AdminFilesOptions
{
    /// <summary>
    /// The public base URL of the files. The public URL of a file is this value plus its path. It is
    /// an absolute <c>https</c> URL (<c>http</c> only for a loopback host) with no query, fragment or
    /// user information. Required.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>The largest file in bytes: 1 byte to 100 MB. The default is 25 MB.</summary>
    public long MaxFileSize { get; set; } = 25L * 1024 * 1024;

    /// <summary>The most files in one selection: 1 to 100. The default is 20.</summary>
    public int MaxFilesPerUpload { get; set; } = 20;

    /// <summary>
    /// The allowed media types, for example <c>image/png</c>. Only types of the supported table are
    /// valid (png, jpeg, gif, webp, avif, pdf, mp4, webm, mpeg audio, plain text, csv, json, zip).
    /// HTML, SVG, XML, script and executable types are never allowed. The default is every
    /// supported type except <c>application/zip</c>.
    /// </summary>
    public IList<string> AllowedContentTypes { get; } = [.. Files.ContentTypeRules.DefaultMediaTypes];

    /// <summary>The <c>Cache-Control</c> value that is stored with a file. The default is <c>public, max-age=86400</c>.</summary>
    public string CacheControl { get; set; } = "public, max-age=86400";

    /// <summary>The entries in one list page: 10 to 200. The default is 100.</summary>
    public int PageSize { get; set; } = 100;

    /// <summary>The largest image in bytes that the list shows inline. The default is 1 MB.</summary>
    public long ThumbnailMaxSize { get; set; } = 1024 * 1024;

    /// <summary>The folder for the temporary copy of an upload. The default is the system temp folder.</summary>
    public string? TempDirectory { get; set; }

    /// <summary>The most uploads that run at the same time in this process: 1 to 16. The default is 4.</summary>
    public int MaxConcurrentUploads { get; set; } = 4;
}

/// <summary>The options of the local file system store.</summary>
public sealed class AdminLocalFilesOptions
{
    /// <summary>The absolute path of the directory that holds the files. It is created when it is missing. Required.</summary>
    public string? RootDirectory { get; set; }
}
