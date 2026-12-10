namespace AdminKit.Files;

/// <summary>Why a Files operation did not work. The page shows a text for each value.</summary>
internal enum FilesError
{
    Unavailable,
    AccessDenied,
    NotFound,
    NotEmpty,
    Invalid,
    TooLarge,
    TypeNotAllowed,
    ContentMismatch,
    NameNotUsable,
    UploadInterrupted,
    NameTaken,
    Forbidden,
}

/// <summary>A refused or failed operation. It has no message text for the user: the page maps <see cref="Error"/>.</summary>
internal sealed class FilesException(FilesError error, Exception? inner = null) : Exception($"Files operation failed: {error}.", inner)
{
    public FilesError Error { get; } = error;
}

/// <summary>An entry of the list with its public URL.</summary>
internal sealed record FileItem(AdminFileEntry Entry, string? Url, bool ShowThumbnail);

/// <summary>One page of the list.</summary>
internal sealed record FileListing(IReadOnlyList<FileItem> Items, string? Continuation, int SkippedCount);

/// <summary>A stored upload.</summary>
internal sealed record UploadResult(AdminFilePath Path, string Url, long Size, string ContentType);
