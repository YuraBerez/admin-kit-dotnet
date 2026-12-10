using AdminKit.Files.AzureBlob;

namespace AdminKit;

/// <summary>Chooses Azure Blob Storage as the store of the Files module.</summary>
public static class AdminKitFilesAzureBlobExtensions
{
    /// <summary>Stores the files in an Azure Blob Storage container (package <c>AdminKit.Files.AzureBlob</c>).</summary>
    /// <param name="builder">The builder that <c>AddAdminFiles</c> returned.</param>
    /// <param name="configure">Sets the options. The container and one way to reach it are required.</param>
    /// <returns>The builder.</returns>
    public static AdminFilesBuilder UseAzureBlob(this AdminFilesBuilder builder, Action<AdminAzureBlobFilesOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AdminAzureBlobFilesOptions();
        configure(options);
        return builder.UseStore("Azure Blob", services => AzureBlobFileStore.Create(options, services), () => AzureBlobFileStore.Validate(options));
    }
}
