namespace AdminKit;

/// <summary>
/// The storage port of the Files module. A store keeps files under canonical paths
/// (<see cref="AdminFilePath"/>). It is thread-safe and registered as a singleton. A store never
/// overwrites a file and has no rename or move. Every method honors the cancellation token.
/// </summary>
/// <remarks>
/// A new member of this interface is a breaking change for every store, so the interface stays
/// small. A store parses the paths it gets again (it can be used outside the module), and it
/// throws <see cref="AdminFileStoreException"/> for a failure of the storage.
/// </remarks>
public interface IAdminFileStore
{
    /// <summary>
    /// Lists the direct children of a folder. Inside a page the sub-folders come first, then the files,
    /// each group by name. A store that lists in the order of its storage (a blob store) does not keep
    /// folders first across pages; no entry is missing or repeated. A name that <see cref="AdminFilePath"/> does not accept is skipped and counted in
    /// <see cref="AdminFilePage.SkippedCount"/>; the store never throws for it.
    /// </summary>
    /// <param name="folder">The folder, or null for the root.</param>
    /// <param name="continuation">The token of the previous page, or null for the first page.</param>
    /// <param name="pageSize">The most entries in the page (1 to 200).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    /// <exception cref="AdminFileStoreException">The storage failed.</exception>
    Task<AdminFilePage> ListAsync(AdminFilePath? folder, string? continuation, int pageSize, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the file only when the path is free. It never overwrites, and two calls for one path
    /// give one <see cref="AdminFilePutOutcome.Created"/> and the others
    /// <see cref="AdminFilePutOutcome.AlreadyExists"/>.
    /// </summary>
    /// <param name="request">The file and its headers.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="AdminFileStoreException">The storage failed.</exception>
    Task<AdminFilePutOutcome> PutAsync(AdminFilePutRequest request, CancellationToken cancellationToken);

    /// <summary>Deletes a file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>False when the file does not exist.</returns>
    /// <exception cref="AdminFileStoreException">The storage failed.</exception>
    Task<bool> DeleteAsync(AdminFilePath path, CancellationToken cancellationToken);

    /// <summary>Creates an empty folder. It does nothing when the folder exists.</summary>
    /// <param name="folder">The path of the folder.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the folder exists.</returns>
    /// <exception cref="AdminFileStoreException">The storage failed.</exception>
    Task CreateFolderAsync(AdminFilePath folder, CancellationToken cancellationToken);

    /// <summary>Deletes a folder that holds nothing. A folder with a file or a sub-folder stays.</summary>
    /// <param name="folder">The path of the folder.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="AdminFileStoreException">The storage failed.</exception>
    Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken cancellationToken);
}
