using AdminKit.Files.AzureBlob;
using AdminKit.Files.Tests;
using Azure.Storage.Blobs;

namespace AdminKit.Files.AzureBlob.Tests;

/// <summary>The shared store contract on Azure Blob Storage (Azurite).</summary>
[Trait("Category", "Docker")]
public sealed class AzureBlobStoreContractTests(AzuriteFixture azurite) : FileStoreContractTests, IClassFixture<AzuriteFixture>
{
    private BlobContainerClient? _container;

    protected override async Task<IAdminFileStore> CreateStoreAsync()
    {
        _container = await azurite.NewContainerAsync();
        return new AzureBlobFileStore(_container, null, createContainer: false);
    }

    protected override async Task PutForeignAsync(string key) =>
        await _container!.GetBlobClient(key).UploadAsync(new BinaryData(Samples.Png));

    protected override async Task<byte[]?> ReadAsync(AdminFilePath path)
    {
        var blob = _container!.GetBlobClient(path.Value);
        if (!await blob.ExistsAsync())
        {
            return null;
        }

        return (await blob.DownloadContentAsync()).Value.Content.ToArray();
    }
}
