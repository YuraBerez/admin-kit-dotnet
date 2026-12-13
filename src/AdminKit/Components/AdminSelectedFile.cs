using Microsoft.AspNetCore.Components.Forms;

namespace AdminKit.Components;

/// <summary>
/// A file that the admin selected in <see cref="AdminFileInput"/> or <see cref="AdminImagePicker"/>.
/// The values come from the browser, so they are not a security check: the host must check the file
/// signature (the first bytes) and the real size before it stores or serves the file.
/// </summary>
public sealed class AdminSelectedFile
{
    private readonly IBrowserFile _file;
    private readonly long _maxFileSize;

    internal AdminSelectedFile(IBrowserFile file, long maxFileSize)
    {
        _file = file;
        _maxFileSize = maxFileSize;
    }

    /// <summary>The file name from the browser. It is user input: do not trust it.</summary>
    public string Name => _file.Name;

    /// <summary>The size in bytes, as the browser reports it.</summary>
    public long Size => _file.Size;

    /// <summary>The media type, as the browser reports it. It comes from the file extension.</summary>
    public string ContentType => _file.ContentType;

    /// <summary>
    /// Opens the file. This is the only way to read it: the size limit of the input applies here
    /// (an <see cref="IOException"/> when the file is larger). No bytes travel to the server before
    /// the host reads the stream. The caller disposes the stream.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    /// <exception cref="IOException">The file is larger than the limit of the input.</exception>
    public Task<Stream> OpenAsync(CancellationToken cancellationToken = default)
    {
        if (Size > _maxFileSize)
        {
            return Task.FromException<Stream>(new IOException("The file is larger than the limit of the input."));
        }

        return Task.FromResult<Stream>(_file.OpenReadStream(_maxFileSize, cancellationToken));
    }
}
