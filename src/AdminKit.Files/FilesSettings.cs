namespace AdminKit.Files;

/// <summary>The checked, read-only copy of <see cref="AdminFilesOptions"/> that the module uses.</summary>
internal sealed class FilesSettings
{
    public const long HardMaxFileSize = 100L * 1024 * 1024;

    public FilesSettings(AdminFilesOptions options)
    {
        PublicBaseUrl = PublicUrlBuilder.NormalizeBase(options.PublicBaseUrl);
        RawPublicBaseUrl = options.PublicBaseUrl;
        MaxFileSize = options.MaxFileSize;
        MaxFilesPerUpload = options.MaxFilesPerUpload;
        RequestedMediaTypes = [.. options.AllowedContentTypes];
        CacheControl = options.CacheControl;
        PageSize = options.PageSize;
        ThumbnailMaxSize = options.ThumbnailMaxSize;
        TempDirectory = options.TempDirectory;
        MaxConcurrentUploads = options.MaxConcurrentUploads;
        AllowedRules = [.. RequestedMediaTypes.Select(ContentTypeRules.ForMediaType).OfType<FileTypeRule>().Distinct()];
        UploadGate = new SemaphoreSlim(Math.Clamp(MaxConcurrentUploads, 1, 16));
    }

    /// <summary>The normalized base URL without a trailing slash; null when it is not valid.</summary>
    public string? PublicBaseUrl { get; }

    public string? RawPublicBaseUrl { get; }

    public long MaxFileSize { get; }

    public int MaxFilesPerUpload { get; }

    public IReadOnlyList<string> RequestedMediaTypes { get; }

    public IReadOnlyList<FileTypeRule> AllowedRules { get; }

    public string CacheControl { get; }

    public int PageSize { get; }

    public long ThumbnailMaxSize { get; }

    public string? TempDirectory { get; }

    public int MaxConcurrentUploads { get; }

    /// <summary>The process-wide limit of running uploads.</summary>
    public SemaphoreSlim UploadGate { get; }

    public string TempFolder => string.IsNullOrWhiteSpace(TempDirectory) ? Path.GetTempPath() : TempDirectory;

    /// <summary>The problems of the settings, one text for each.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(RawPublicBaseUrl))
        {
            errors.Add("PublicBaseUrl is required.");
        }
        else if (PublicBaseUrl is null)
        {
            errors.Add("PublicBaseUrl must be an absolute https URL (http only for a loopback host) with no query, fragment or user information.");
        }

        if (MaxFileSize is < 1 or > HardMaxFileSize)
        {
            errors.Add("MaxFileSize must be between 1 byte and 100 MB.");
        }

        if (MaxFilesPerUpload is < 1 or > 100)
        {
            errors.Add("MaxFilesPerUpload must be between 1 and 100.");
        }

        if (PageSize is < 10 or > 200)
        {
            errors.Add("PageSize must be between 10 and 200.");
        }

        if (ThumbnailMaxSize < 0)
        {
            errors.Add("ThumbnailMaxSize must not be negative.");
        }

        if (MaxConcurrentUploads is < 1 or > 16)
        {
            errors.Add("MaxConcurrentUploads must be between 1 and 16.");
        }

        if (TempDirectory is not null && !Path.IsPathRooted(TempDirectory))
        {
            errors.Add("TempDirectory must be an absolute path.");
        }

        if (string.IsNullOrWhiteSpace(CacheControl) || CacheControl.Length > 200 || CacheControl.Any(c => c is < ' ' or > '~'))
        {
            errors.Add("CacheControl must be 1 to 200 printable ASCII characters.");
        }

        if (RequestedMediaTypes.Count == 0)
        {
            errors.Add("AllowedContentTypes must have at least one type.");
        }

        foreach (var type in RequestedMediaTypes)
        {
            if (ContentTypeRules.DeniedMediaTypes.Contains(type))
            {
                errors.Add($"AllowedContentTypes: '{type}' is never allowed (active content).");
            }
            else if (ContentTypeRules.ForMediaType(type) is null)
            {
                errors.Add($"AllowedContentTypes: '{type}' is not a supported type.");
            }
        }

        return errors;
    }
}
