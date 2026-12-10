using AdminKit.Files;

namespace AdminKit;

/// <summary>Adds the Files module to AdminKit.</summary>
public static class AdminKitBuilderFilesExtensions
{
    /// <summary>
    /// Adds the Files module (module ID <c>files</c>, route <c>/files</c>, permissions
    /// <c>files.view</c>, <c>files.upload</c>, <c>files.delete</c>). Choose the store on the returned
    /// builder, for example <c>.UseLocalFileSystem(o =&gt; o.RootDirectory = "...")</c>.
    /// </summary>
    /// <param name="builder">The AdminKit builder.</param>
    /// <param name="configure">Sets the options. <see cref="AdminFilesOptions.PublicBaseUrl"/> is required.</param>
    /// <returns>The builder to choose the store.</returns>
    public static AdminFilesBuilder AddAdminFiles(this AdminKitBuilder builder, Action<AdminFilesOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AdminFilesOptions();
        configure(options);
        builder.AddModule(new FilesModule(new FilesSettings(options)));
        return new AdminFilesBuilder(builder.Services);
    }
}
