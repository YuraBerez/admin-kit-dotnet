namespace AdminKit.Components;

/// <summary>Why <see cref="AdminFileInput"/> did not accept a selected file.</summary>
public enum AdminFileRejectionReason
{
    /// <summary>The file is larger than <see cref="AdminFileInput.MaxFileSize"/>.</summary>
    TooLarge,

    /// <summary>The type or the extension of the file is not in <see cref="AdminFileInput.Accept"/>.</summary>
    WrongType,

    /// <summary>The selection has more files than <see cref="AdminFileInput.MaxFiles"/>.</summary>
    TooMany,
}
