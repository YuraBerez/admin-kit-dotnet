namespace AdminKit.Files;

/// <summary>
/// A file store over a directory. Every path is canonical (<see cref="AdminFilePath"/>) and is
/// resolved under the root; a link in the path is refused. A write is create-only: it copies to a
/// temp file, reserves the target with <c>FileMode.CreateNew</c> (the operating system makes that
/// atomic), then renames the temp file over its own reservation.
/// </summary>
internal sealed class LocalFileStore : IAdminFileStore
{
    private const string TempFolderName = ".tmp";
    private static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(24);

    private readonly string _root;
    private readonly string _rootWithSeparator;
    private int _cleaned;

    public LocalFileStore(string rootDirectory)
    {
        _root = Path.GetFullPath(rootDirectory);
        _rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
    }

    /// <summary>The problems of the options, or none. It also tests a write in the directory.</summary>
    public static IEnumerable<string> Validate(AdminLocalFilesOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.RootDirectory) || !Path.IsPathRooted(options.RootDirectory))
        {
            return ["RootDirectory is required and must be an absolute path."];
        }

        try
        {
            var root = Path.GetFullPath(options.RootDirectory);
            Directory.CreateDirectory(root);
            var probe = Path.Combine(root, $".probe-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, [1]);
            File.Delete(probe);
            return [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return [$"RootDirectory is not writable ({e.GetType().Name})."];
        }
    }

    public Task<AdminFilePage> ListAsync(AdminFilePath? folder, string? continuation, int pageSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        return Guard(() =>
        {
            CleanStaleTempFiles();
            var directory = folder is { } f ? ResolveExisting(f) : _root;
            if (!Directory.Exists(directory))
            {
                return new AdminFilePage([], null, 0);
            }

            var skipped = 0;
            var folders = new List<AdminFileEntry>();
            var files = new List<AdminFileEntry>();
            foreach (var info in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (folder is null && string.Equals(info.Name, TempFolderName, StringComparison.Ordinal))
                {
                    // The store's own temp folder: not an entry, and not counted.
                    continue;
                }

                if (!AdminFilePath.IsValidSegment(info.Name) || info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    skipped++;
                    continue;
                }

                if (!AdminFilePath.TryParse(folder is { } parent ? $"{parent.Value}/{info.Name}" : info.Name, out var path))
                {
                    skipped++;
                    continue;
                }

                if (info is DirectoryInfo)
                {
                    folders.Add(new AdminFileEntry(path, true, null, null, null));
                }
                else if (info is FileInfo file)
                {
                    var extension = Path.GetExtension(file.Name).TrimStart('.');
                    files.Add(new AdminFileEntry(path, false, file.Length, ContentTypeRules.ForExtension(extension)?.StoredContentType, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
                }
            }

            folders.Sort(static (a, b) => string.CompareOrdinal(a.Path.Name, b.Path.Name));
            files.Sort(static (a, b) => string.CompareOrdinal(a.Path.Name, b.Path.Name));
            IEnumerable<AdminFileEntry> ordered = folders.Concat(files);
            if (continuation is { Length: > 1 } && continuation[0] is 'd' or 'f')
            {
                var afterFolders = continuation[0] == 'f';
                var afterName = continuation[1..];
                ordered = ordered.Where(e => IsAfter(e, afterFolders, afterName));
            }

            var page = ordered.Take(pageSize + 1).ToList();
            var more = page.Count > pageSize;
            if (more)
            {
                page.RemoveAt(page.Count - 1);
            }

            var next = more && page.Count > 0 ? (page[^1].IsFolder ? "d" : "f") + page[^1].Path.Name : null;
            // A skipped entry has no place in the order, so it is counted once, on the last page.
            return new AdminFilePage(page, next, more ? 0 : skipped);
        });
    }

    public async Task<AdminFilePutOutcome> PutAsync(AdminFilePutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequirePath(request.Path);
        cancellationToken.ThrowIfCancellationRequested();
        var target = Resolve(request.Path);
        string? temp = null;
        var reserved = false;
        try
        {
            EnsureNoLink(request.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            temp = Path.Combine(_root, TempFolderName, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
            if (request.Content.CanSeek)
            {
                request.Content.Position = 0;
            }

            var destination = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            await using (destination.ConfigureAwait(false))
            {
                await request.Content.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                // The reservation is the atomic decision: only one writer creates the name.
                var reservation = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await reservation.DisposeAsync().ConfigureAwait(false);
                reserved = true;
            }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target))
            {
                return AdminFilePutOutcome.AlreadyExists;
            }

            File.Move(temp, target, overwrite: true);
            reserved = false;
            return AdminFilePutOutcome.Created;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw Wrap(e);
        }
        finally
        {
            DeleteQuietly(temp);
            if (reserved)
            {
                DeleteQuietly(target);
            }
        }
    }

    public Task<bool> DeleteAsync(AdminFilePath path, CancellationToken cancellationToken)
    {
        RequirePath(path);
        cancellationToken.ThrowIfCancellationRequested();
        return Guard(() =>
        {
            var target = ResolveExisting(path);
            if (!File.Exists(target))
            {
                return false;
            }

            File.Delete(target);
            return true;
        });
    }

    public Task CreateFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        RequirePath(folder);
        cancellationToken.ThrowIfCancellationRequested();
        return Guard(() =>
        {
            var target = Resolve(folder);
            EnsureNoLink(folder);
            if (File.Exists(target))
            {
                throw new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "A file has this name.");
            }

            Directory.CreateDirectory(target);
            return true;
        });
    }

    public Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        RequirePath(folder);
        cancellationToken.ThrowIfCancellationRequested();
        return Guard(() =>
        {
            var target = ResolveExisting(folder);
            if (!Directory.Exists(target))
            {
                return AdminFileFolderDeleteOutcome.NotFound;
            }

            // Any entry, also one that the listing skips, keeps the folder.
            if (Directory.EnumerateFileSystemEntries(target).Any())
            {
                return AdminFileFolderDeleteOutcome.NotEmpty;
            }

            Directory.Delete(target, recursive: false);
            return AdminFileFolderDeleteOutcome.Deleted;
        });
    }

    private static bool IsAfter(AdminFileEntry entry, bool afterFolders, string afterName)
    {
        // Order: folders by name, then files by name. The token is the last entry of the previous page.
        if (afterFolders)
        {
            return !entry.IsFolder && string.CompareOrdinal(entry.Path.Name, afterName) > 0;
        }

        return entry.IsFolder ? string.CompareOrdinal(entry.Path.Name, afterName) > 0 : true;
    }

    private static void RequirePath(AdminFilePath path)
    {
        if (path.IsEmpty || !AdminFilePath.TryParse(path.Value, out _))
        {
            throw new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "The path is not valid.");
        }
    }

    // The full path under the root. A canonical path cannot leave the root; the prefix check is a second guard.
    private string Resolve(AdminFilePath path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, path.Value.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(_rootWithSeparator, StringComparison.Ordinal))
        {
            throw new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "The path is not valid.");
        }

        return full;
    }

    private string ResolveExisting(AdminFilePath path)
    {
        var full = Resolve(path);
        EnsureNoLink(path);
        return full;
    }

    // Refuses a symbolic link or a junction on the path below the root (the root itself can be a link).
    private void EnsureNoLink(AdminFilePath path)
    {
        var current = _root;
        foreach (var segment in path.Segments)
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.Exists && (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                throw new AdminFileStoreException(AdminFileStoreErrorKind.Invalid, "The path crosses a link.");
            }
        }
    }

    private void CleanStaleTempFiles()
    {
        if (Interlocked.Exchange(ref _cleaned, 1) == 1)
        {
            return;
        }

        var folder = Path.Combine(_root, TempFolderName);
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in new DirectoryInfo(folder).EnumerateFiles().Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > StaleTempAge))
        {
            DeleteQuietly(file.FullName);
        }
    }

    private static void DeleteQuietly(string? file)
    {
        try
        {
            if (file is not null)
            {
                File.Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover temp file is removed by the next start.
        }
    }

    private static Task<T> Guard<T>(Func<T> work)
    {
        try
        {
            return Task.FromResult(work());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw Wrap(e);
        }
    }

    private static AdminFileStoreException Wrap(Exception e) => e is UnauthorizedAccessException
        ? new AdminFileStoreException(AdminFileStoreErrorKind.AccessDenied, "The file store refused access.", e)
        : new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "The file store failed.", e);
}
