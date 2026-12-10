using System.Net;
using AdminKit.Files.AzureBlob;
using AdminKit.Files.Tests;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;

namespace AdminKit.Files.AzureBlob.Tests;

/// <summary>What is specific to Azure Blob Storage: headers, the key prefix, the marker and the errors (Azurite).</summary>
[Trait("Category", "Docker")]
public sealed class AzureBlobStoreTests(AzuriteFixture azurite) : IClassFixture<AzuriteFixture>
{
    private static AdminFilePutRequest Request(string path, string? disposition = null) =>
        new(AdminFilePath.Parse(path), new MemoryStream(Samples.Png), Samples.Png.Length, "image/png", "public, max-age=60", disposition);

    [Fact]
    public async Task The_public_url_serves_the_bytes_with_the_stored_content_type_and_cache_control()
    {
        var container = await azurite.NewContainerAsync();
        var store = new AzureBlobFileStore(container, null, false);

        await store.PutAsync(Request("images/logo.png"), default);
        await store.PutAsync(Request("notes.png", "attachment"), default);

        using var http = new HttpClient();
        using var response = await http.GetAsync(container.GetBlobClient("images/logo.png").Uri);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("public, max-age=60", response.Headers.CacheControl!.ToString());
        Assert.Equal(Samples.Png, await response.Content.ReadAsByteArrayAsync());
        using var attachment = await http.GetAsync(container.GetBlobClient("notes.png").Uri);
        Assert.Equal("attachment", attachment.Content.Headers.ContentDisposition!.DispositionType);
    }

    [Fact]
    public async Task The_container_does_not_list_for_an_anonymous_client()
    {
        var container = await azurite.NewContainerAsync();

        using var http = new HttpClient();
        using var response = await http.GetAsync(container.Uri + "?restype=container&comp=list");

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_key_prefix_holds_all_blobs_and_other_keys_do_not_show()
    {
        var container = await azurite.NewContainerAsync();
        await container.GetBlobClient("outside.png").UploadAsync(new BinaryData(Samples.Png));
        var store = new AzureBlobFileStore(container, "media/uploads", false);

        await store.PutAsync(Request("a.png"), default);
        await store.CreateFolderAsync(AdminFilePath.Parse("docs"), default);
        var page = await store.ListAsync(null, null, 50, default);

        Assert.Equal(["docs", "a.png"], page.Entries.Select(e => e.Path.Value));
        Assert.Equal(0, page.SkippedCount);
        Assert.True(await container.GetBlobClient("media/uploads/a.png").ExistsAsync());
        Assert.True(await container.GetBlobClient("media/uploads/docs/.folder").ExistsAsync());
        Assert.True(await container.GetBlobClient("outside.png").ExistsAsync());
    }

    [Fact]
    public async Task A_folder_marker_has_no_content_and_a_second_create_is_not_an_error()
    {
        var container = await azurite.NewContainerAsync();
        var store = new AzureBlobFileStore(container, null, false);

        await store.CreateFolderAsync(AdminFilePath.Parse("docs"), default);
        await store.CreateFolderAsync(AdminFilePath.Parse("docs"), default);

        var marker = (await container.GetBlobClient("docs/.folder").GetPropertiesAsync()).Value;
        Assert.Equal(0, marker.ContentLength);
    }

    [Fact]
    public async Task A_foreign_blob_keeps_a_folder_from_being_deleted()
    {
        var container = await azurite.NewContainerAsync();
        var store = new AzureBlobFileStore(container, null, false);
        await store.CreateFolderAsync(AdminFilePath.Parse("docs"), default);
        await container.GetBlobClient("docs/Foreign File").UploadAsync(new BinaryData(Samples.Png));

        Assert.Equal(AdminFileFolderDeleteOutcome.NotEmpty, await store.DeleteFolderAsync(AdminFilePath.Parse("docs"), default));
    }

    [Fact]
    public async Task The_container_is_created_when_it_is_missing_and_the_option_is_on_and_not_public()
    {
        var name = "c" + Guid.NewGuid().ToString("N")[..20];
        var container = new BlobContainerClient(azurite.ConnectionString, name);
        var store = new AzureBlobFileStore(container, null, createContainer: true);

        await store.PutAsync(Request("a.png"), default);

        var properties = (await container.GetPropertiesAsync()).Value;
        Assert.Equal(Azure.Storage.Blobs.Models.PublicAccessType.None, properties.PublicAccess ?? Azure.Storage.Blobs.Models.PublicAccessType.None);
    }

    [Fact]
    public async Task A_missing_container_is_a_not_found_error()
    {
        var container = new BlobContainerClient(azurite.ConnectionString, "missing" + Guid.NewGuid().ToString("N")[..10]);
        var store = new AzureBlobFileStore(container, null, false);

        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => store.ListAsync(null, null, 10, default));

        Assert.Equal(AdminFileStoreErrorKind.NotFound, error.Kind);
    }

    [Fact]
    public async Task A_wrong_key_is_an_access_error_without_the_key_in_the_message()
    {
        var wrong = azurite.ConnectionString.Replace("Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==", Convert.ToBase64String(new byte[64]), StringComparison.Ordinal);
        var store = new AzureBlobFileStore(new BlobContainerClient(wrong, "anything", new BlobClientOptions()), null, false);

        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => store.ListAsync(null, null, 10, default));

        Assert.Equal(AdminFileStoreErrorKind.AccessDenied, error.Kind);
        Assert.DoesNotContain("AccountKey", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreachable_endpoint_is_an_unavailable_error_after_the_configured_retries()
    {
        var options = new AdminAzureBlobFilesOptions
        {
            ConnectionString = "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=" + Convert.ToBase64String(new byte[64]) + ";BlobEndpoint=http://127.0.0.1:1/devstoreaccount1;",
            Container = "files",
            MaxRetries = 1,
            NetworkTimeout = TimeSpan.FromSeconds(2),
        };
        using var store = AzureBlobFileStore.Create(options, null!);

        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => store.ListAsync(null, null, 10, default));

        Assert.Equal(AdminFileStoreErrorKind.Unavailable, error.Kind);
    }

    [Fact]
    public async Task A_canceled_call_throws_a_cancellation_and_not_a_store_error()
    {
        var container = await azurite.NewContainerAsync();
        var store = new AzureBlobFileStore(container, null, false);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.PutAsync(Request("a.png"), cancel.Token));
    }

    [Fact]
    public async Task A_retry_after_a_lost_reply_is_a_created_file_and_not_a_clash()
    {
        var container = await azurite.NewContainerAsync();
        var policy = new LoseFirstReplyPolicy();
        var clientOptions = new BlobClientOptions();
        clientOptions.Retry.Delay = TimeSpan.FromMilliseconds(10);
        clientOptions.Retry.MaxDelay = TimeSpan.FromMilliseconds(20);
        clientOptions.AddPolicy(policy, HttpPipelinePosition.PerRetry);
        var store = new AzureBlobFileStore(new BlobContainerClient(azurite.ConnectionString, container.Name, clientOptions), null, false);

        var outcome = await store.PutAsync(Request("a.png"), default);

        Assert.Equal(AdminFilePutOutcome.Created, outcome);
        Assert.True(policy.Lost, "The test must lose one reply.");
        Assert.Equal(2, policy.Puts);
        Assert.Single((await store.ListAsync(null, null, 10, default)).Entries);
    }

    [Fact]
    public async Task A_blob_that_another_upload_wrote_is_still_a_clash()
    {
        var container = await azurite.NewContainerAsync();
        var store = new AzureBlobFileStore(container, null, false);
        await store.PutAsync(Request("a.png"), default);

        Assert.Equal(AdminFilePutOutcome.AlreadyExists, await store.PutAsync(Request("a.png"), default));
    }

    // Lets the first successful PUT of a blob reach the storage and then fails the call, as a lost reply does.
    private sealed class LoseFirstReplyPolicy : HttpPipelinePolicy
    {
        public bool Lost { get; private set; }

        public int Puts { get; private set; }

        public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) =>
            ProcessAsync(message, pipeline).AsTask().GetAwaiter().GetResult();

        public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            await ProcessNextAsync(message, pipeline);
            if (message.Request.Method == RequestMethod.Put && message.Request.Uri.Path.EndsWith("/a.png", StringComparison.Ordinal))
            {
                Puts++;
                if (!Lost && message.Response.Status is >= 200 and < 300)
                {
                    Lost = true;
                    throw new IOException("The reply was lost.");
                }
            }
        }
    }
}
