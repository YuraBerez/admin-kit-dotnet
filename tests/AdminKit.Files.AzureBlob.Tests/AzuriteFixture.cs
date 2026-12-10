using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Testcontainers.Azurite;

namespace AdminKit.Files.AzureBlob.Tests;

/// <summary>One Azurite container (the Azure Blob Storage emulator) for all tests of a class.</summary>
public sealed class AzuriteFixture : IAsyncLifetime
{
    // The SDK can use a newer service version than the emulator knows; the emulator then needs this flag.
    private readonly AzuriteContainer _container = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:3.35.0")
        .WithCommand("--skipApiVersionCheck")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public Task InitializeAsync() => _container.StartAsync();

    public async Task DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Creates a new empty container with anonymous read access to single blobs (level Blob).</summary>
    public async Task<BlobContainerClient> NewContainerAsync()
    {
        var client = new BlobContainerClient(ConnectionString, "t" + Guid.NewGuid().ToString("N")[..20]);
        await client.CreateAsync(PublicAccessType.Blob);
        return client;
    }
}
