using AdminKit.Files;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit;

/// <summary>
/// Chooses the file store of the Files module. Call exactly one <c>Use...</c> method: the start fails
/// with none or with two. The store packages add their own methods
/// (<c>UseAzureBlob</c>, <c>UseS3</c>).
/// </summary>
public sealed class AdminFilesBuilder
{
    internal AdminFilesBuilder(IServiceCollection services) => Services = services;

    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Stores the files in a directory of the local file system.</summary>
    /// <param name="configure">Sets <see cref="AdminLocalFilesOptions.RootDirectory"/>.</param>
    /// <returns>This builder.</returns>
    public AdminFilesBuilder UseLocalFileSystem(Action<AdminLocalFilesOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AdminLocalFilesOptions();
        configure(options);
        return UseStore(
            "local file system",
            _ => new LocalFileStore(options.RootDirectory ?? string.Empty),
            () => LocalFileStore.Validate(options));
    }

    /// <summary>
    /// Registers a file store (the way that the store packages work, and a way for a host to write its
    /// own). The store is a singleton and must be thread-safe.
    /// </summary>
    /// <param name="name">A short name for messages, for example <c>S3</c>.</param>
    /// <param name="factory">Creates the store. It runs once.</param>
    /// <param name="validate">Returns the problems of the store options, or null; it runs at start.</param>
    /// <returns>This builder.</returns>
    public AdminFilesBuilder UseStore(string name, Func<IServiceProvider, IAdminFileStore> factory, Func<IEnumerable<string>>? validate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        Services.AddSingleton(new FilesStoreRegistration(name, validate));
        Services.AddSingleton<IAdminFileStore>(factory);
        return this;
    }
}

/// <summary>A store that a host selected; the start check counts them.</summary>
internal sealed record FilesStoreRegistration(string Name, Func<IEnumerable<string>>? Validate);
