using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;
using Microsoft.Extensions.Primitives;

namespace AdminKit.Files;

/// <summary>
/// A read-only file provider for the public file server. It serves only regular files under the
/// real root: a path where the file, or any directory above it below the root, is a symbolic link
/// or a reparse point is "not found". So a link that someone puts in the directory cannot make the
/// server read a file outside it. It never lists a directory.
/// </summary>
internal sealed class RegularFilesFileProvider : IFileProvider, IDisposable
{
    private readonly string _root;
    private readonly PhysicalFileProvider _inner;

    public RegularFilesFileProvider(string root)
    {
        _root = Path.GetFullPath(root);
        _inner = new PhysicalFileProvider(_root, ExclusionFilters.Hidden | ExclusionFilters.System);
    }

    public void Dispose() => _inner.Dispose();

    public IFileInfo GetFileInfo(string subpath) =>
        IsRegularPath(subpath) ? _inner.GetFileInfo(subpath) : new NotFoundFileInfo(subpath);

    public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    private bool IsRegularPath(string subpath)
    {
        var segments = subpath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".."))
        {
            return false;
        }

        var current = _root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (!info.Exists)
            {
                // Nothing there (or a broken link): the inner provider answers "not found".
                return true;
            }

            if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }
        }

        return true;
    }
}
