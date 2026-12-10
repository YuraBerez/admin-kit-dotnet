namespace AdminKit;

/// <summary>An entry of a folder listing.</summary>
/// <param name="Path">The path of the file or folder.</param>
/// <param name="IsFolder">True for a folder.</param>
/// <param name="Size">The size in bytes; null for a folder.</param>
/// <param name="ContentType">The stored content type; null for a folder or when the store has none.</param>
/// <param name="LastModified">The time of the last change; null for a folder or when unknown.</param>
public sealed record AdminFileEntry(AdminFilePath Path, bool IsFolder, long? Size, string? ContentType, DateTimeOffset? LastModified);

/// <summary>One page of a folder listing.</summary>
/// <param name="Entries">The entries of the page: folders first, then files.</param>
/// <param name="Continuation">The token of the next page, or null for the last page.</param>
/// <param name="SkippedCount">The number of entries that the store skipped on this page because their names are not valid paths. Each skipped entry is counted on exactly one page of a listing, so the sum over the pages is the number of hidden entries.</param>
public sealed record AdminFilePage(IReadOnlyList<AdminFileEntry> Entries, string? Continuation, int SkippedCount);

/// <summary>A file to write.</summary>
/// <param name="Path">The path to create.</param>
/// <param name="Content">The bytes. The stream is seekable; the store reads it from the start.</param>
/// <param name="Length">The number of bytes.</param>
/// <param name="ContentType">The content type to store.</param>
/// <param name="CacheControl">The <c>Cache-Control</c> value to store.</param>
/// <param name="ContentDisposition">The <c>Content-Disposition</c> value to store, or null.</param>
public sealed record AdminFilePutRequest(AdminFilePath Path, Stream Content, long Length, string ContentType, string CacheControl, string? ContentDisposition);

/// <summary>The result of <see cref="IAdminFileStore.PutAsync"/>.</summary>
public enum AdminFilePutOutcome
{
    /// <summary>The file was written.</summary>
    Created = 0,

    /// <summary>The path is taken. Nothing was written.</summary>
    AlreadyExists = 1,
}

/// <summary>The result of <see cref="IAdminFileStore.DeleteFolderAsync"/>.</summary>
public enum AdminFileFolderDeleteOutcome
{
    /// <summary>The folder was deleted.</summary>
    Deleted = 0,

    /// <summary>The folder does not exist.</summary>
    NotFound = 1,

    /// <summary>The folder holds a file or a folder. Nothing was deleted.</summary>
    NotEmpty = 2,
}

/// <summary>The kind of a storage failure.</summary>
public enum AdminFileStoreErrorKind
{
    /// <summary>The storage did not answer in time, or the network failed.</summary>
    Unavailable = 0,

    /// <summary>The storage refused the credentials.</summary>
    AccessDenied = 1,

    /// <summary>A container, bucket or directory that the store needs does not exist.</summary>
    NotFound = 2,

    /// <summary>The request is not valid for this store (for example a path that crosses a file).</summary>
    Invalid = 3,
}

/// <summary>
/// A failure of the storage. The message holds no secret, no connection string and no file name; the
/// inner exception has the cause.
/// </summary>
public sealed class AdminFileStoreException : Exception
{
    /// <summary>Creates the exception.</summary>
    public AdminFileStoreException()
        : this(AdminFileStoreErrorKind.Unavailable, "The file store failed.")
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    public AdminFileStoreException(string message)
        : this(AdminFileStoreErrorKind.Unavailable, message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public AdminFileStoreException(string message, Exception innerException)
        : this(AdminFileStoreErrorKind.Unavailable, message, innerException)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="kind">The kind of failure.</param>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause, or null.</param>
    public AdminFileStoreException(AdminFileStoreErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException) => Kind = kind;

    /// <summary>The kind of failure.</summary>
    public AdminFileStoreErrorKind Kind { get; }
}
