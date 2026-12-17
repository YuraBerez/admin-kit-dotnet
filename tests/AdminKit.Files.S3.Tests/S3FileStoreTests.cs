using System.Net;
using AdminKit.Files.S3;
using AdminKit.Files.Tests;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.Minio;

namespace AdminKit.Files.S3.Tests;

/// <summary>One MinIO container for all S3 tests. ADMINKIT_TEST_MINIO_IMAGE changes the image.</summary>
public sealed class MinioFixture : IAsyncLifetime
{
    private const string DefaultImage = "cgr.dev/chainguard/minio@sha256:f0c756e741c11dc1f85618403c28c39915cd5618ce41437aac80dfdfc4579d6d";
    private MinioContainer? _container;

    public string Endpoint => (_container?.GetConnectionString() is { } c ? (c.Contains("://", StringComparison.Ordinal) ? c : "http://" + c) : throw new InvalidOperationException("MinIO is not started.")).TrimEnd('/');

    public static string User => "adminkit-test";

    public static string Password => "adminkit-test-secret";

    public async Task InitializeAsync()
    {
        var image = Environment.GetEnvironmentVariable("ADMINKIT_TEST_MINIO_IMAGE") is { Length: > 0 } custom ? custom : DefaultImage;
        _container = new MinioBuilder(image).WithUsername(User).WithPassword(Password).Build();
        await _container.StartAsync();
        await WaitUntilServingAsync();
    }

    // The container is "started" when its health URL answers, which can be before it stores objects: a first
    // PutObject then fails. Wait on state, not on a fixed delay: a bucket must be created and deleted.
    private async Task WaitUntilServingAsync()
    {
        using var probe = CreateClient();
        var bucket = "ready-" + Guid.NewGuid().ToString("N")[..16];
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            try
            {
                await probe.PutBucketAsync(bucket);
                break;
            }
            catch (Exception e) when (IsNotServingYet(e) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
            }
        }

        // The bucket exists now: only the object round trip repeats, so a partial success cannot block a retry.
        while (true)
        {
            try
            {
                await probe.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "ready", ContentBody = "x" });
                await probe.DeleteObjectAsync(bucket, "ready");
                await probe.DeleteBucketAsync(bucket);
                return;
            }
            catch (Exception e) when (IsNotServingYet(e) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
            }
        }
    }

    private static bool IsNotServingYet(Exception e) => e is AmazonServiceException or HttpRequestException or IOException;

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public AmazonS3Client CreateClient() => new(
        new BasicAWSCredentials(User, Password),
        new AmazonS3Config
        {
            ServiceURL = Endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        });
}

/// <summary>Sends each request, then drops the reply of the first successful create (a lost reply).</summary>
internal sealed class DropFirstPutReplyHandler : DelegatingHandler
{
    private int _dropped;

    public DropFirstPutReplyHandler()
        : base(new HttpClientHandler())
    {
    }

    public int Puts { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var isPut = request.Method == HttpMethod.Put && request.Headers.Contains("If-None-Match");
        if (isPut)
        {
            Puts++;
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (isPut && response.IsSuccessStatusCode && Interlocked.Exchange(ref _dropped, 1) == 0)
        {
            response.Dispose();
            throw new HttpRequestException("The reply was lost.", new IOException("Connection reset."));
        }

        return response;
    }
}

internal sealed class FixedHandlerFactory(HttpMessageHandler handler) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(handler, disposeHandler: false);
}

/// <summary>The store contract on MinIO, with an anonymous read policy as a public bucket has.</summary>
[Trait("Category", "Docker")]
public sealed class S3FileStoreTests(MinioFixture minio) : FileStoreContractTests, IClassFixture<MinioFixture>
{
    private readonly string _bucket = "files-" + Guid.NewGuid().ToString("N")[..16];
    private readonly string _prefix = "site/media/";
    private AmazonS3Client? _client;

    private AmazonS3Client Client => _client ?? throw new InvalidOperationException("Not created.");

    protected override async Task<IAdminFileStore> CreateStoreAsync()
    {
        _client = minio.CreateClient();
        await _client.PutBucketAsync(_bucket);
        await _client.PutBucketPolicyAsync(_bucket, $$"""
            {"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":["*"]},"Action":["s3:GetObject"],"Resource":["arn:aws:s3:::{{_bucket}}/*"]}]}
            """);
        return NewStore(conditional: true);
    }

    private S3FileStore NewStore(bool conditional, string? prefix = null) => new(Client, false, _bucket, prefix ?? _prefix, conditional, NullLogger.Instance);

    protected override async Task PutForeignAsync(string key) =>
        await Client.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = _prefix + key, ContentBody = "x" });

    protected override async Task<byte[]?> ReadAsync(AdminFilePath path)
    {
        try
        {
            using var response = await Client.GetObjectAsync(_bucket, _prefix + path.Value);
            using var memory = new MemoryStream();
            await response.ResponseStream.CopyToAsync(memory);
            return memory.ToArray();
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public override async Task DisposeAsync()
    {
        if (_client is not null)
        {
            var list = await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket });
            foreach (var item in list.S3Objects ?? [])
            {
                await _client.DeleteObjectAsync(_bucket, item.Key);
            }

            await _client.DeleteBucketAsync(_bucket);
            _client.Dispose();
        }
    }

    [Fact]
    public async Task The_object_has_the_content_type_and_cache_control_and_the_public_url_serves_it()
    {
        var bytes = Samples.Png;
        var request = new AdminFilePutRequest(AdminFilePath.Parse("pics/a.png"), new MemoryStream(bytes), bytes.Length, "image/png", "public, max-age=60", "inline");
        await Store.PutAsync(request, default);

        using var http = new HttpClient();
        using var response = await http.GetAsync($"{minio.Endpoint}/{_bucket}/{_prefix}pics/a.png");

        Assert.True(response.StatusCode == HttpStatusCode.OK, response.RequestMessage?.RequestUri + " " + await response.Content.ReadAsStringAsync());
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=60", response.Headers.CacheControl?.ToString());
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_retry_after_a_lost_reply_is_created_and_a_real_clash_is_not()
    {
        var handler = new DropFirstPutReplyHandler();
        var config = new AmazonS3Config
        {
            ServiceURL = minio.Endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 2,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            HttpClientFactory = new FixedHandlerFactory(handler),
        };
        using var flaky = new AmazonS3Client(new BasicAWSCredentials(MinioFixture.User, MinioFixture.Password), config);
        var store = new S3FileStore(flaky, false, _bucket, _prefix, true, NullLogger.Instance);

        var first = await store.PutAsync(Request("lost.png", Samples.Png), default);
        var other = await store.PutAsync(Request("lost.png", Samples.Jpeg), default);

        Assert.Equal(AdminFilePutOutcome.Created, first);
        Assert.True(handler.Puts >= 2, "The SDK must have retried the put.");
        Assert.Equal(AdminFilePutOutcome.AlreadyExists, other);
        Assert.Equal(Samples.Png, await ReadAsync(AdminFilePath.Parse("lost.png")));
    }

    [Fact]
    public async Task Keys_with_a_prefix_stay_inside_it()
    {
        await Store.PutAsync(Request("a.png"), default);
        await Client.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = "outside.png", ContentBody = "x" });

        var page = await Store.ListAsync(null, null, 10, default);

        Assert.Equal(["a.png"], page.Entries.Select(e => e.Path.Value));
        Assert.Equal(0, page.SkippedCount);
        Assert.NotNull(await ReadAsync(AdminFilePath.Parse("a.png")));
    }

    [Fact]
    public async Task Without_conditional_writes_a_taken_name_is_found_by_a_check_before_the_put()
    {
        var store = NewStore(conditional: false);
        await store.PutAsync(Request("a.png", Samples.Png), default);

        var second = await store.PutAsync(Request("a.png", Samples.Jpeg), default);

        Assert.Equal(AdminFilePutOutcome.AlreadyExists, second);
        Assert.Equal(Samples.Png, await ReadAsync(AdminFilePath.Parse("a.png")));
    }

    [Fact]
    public async Task A_marker_object_and_a_console_placeholder_make_a_folder_that_can_be_deleted()
    {
        await Client.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = _prefix + "made/", ContentBody = string.Empty });

        var root = await Store.ListAsync(null, null, 10, default);

        Assert.Equal(["made"], root.Entries.Select(e => e.Path.Value));
        Assert.Equal(AdminFileFolderDeleteOutcome.Deleted, await Store.DeleteFolderAsync(AdminFilePath.Parse("made"), default));
    }

    [Fact]
    public async Task A_file_with_the_name_of_a_folder_is_refused()
    {
        await Store.PutAsync(Request("name.png"), default);

        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => Store.CreateFolderAsync(AdminFilePath.Parse("name.png"), default));

        Assert.Equal(AdminFileStoreErrorKind.Invalid, error.Kind);
    }

    [Fact]
    public async Task A_missing_bucket_is_a_store_error_without_the_bucket_name_in_the_message()
    {
        using var client = minio.CreateClient();
        var store = new S3FileStore(client, false, "no-such-bucket-" + Guid.NewGuid().ToString("N")[..8], string.Empty, true, NullLogger.Instance);

        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => store.ListAsync(null, null, 10, default));

        Assert.Equal(AdminFileStoreErrorKind.NotFound, error.Kind);
        Assert.DoesNotContain("no-such-bucket", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrong_credentials_give_access_denied_and_the_secret_is_not_in_the_message()
    {
        var config = new AmazonS3Config { ServiceURL = minio.Endpoint, ForcePathStyle = true, AuthenticationRegion = "us-east-1", MaxErrorRetry = 0 };
        using var client = new AmazonS3Client(new BasicAWSCredentials("wrong-user", "wrong-secret-value"), config);
        var store = new S3FileStore(client, false, _bucket, string.Empty, true, NullLogger.Instance);

        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => store.ListAsync(null, null, 10, default));

        Assert.Equal(AdminFileStoreErrorKind.AccessDenied, error.Kind);
        Assert.DoesNotContain("wrong-secret-value", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_megabyte_and_25_megabytes_are_stored()
    {
        foreach (var size in new[] { 1, 25 * 1024 * 1024 })
        {
            var bytes = new byte[size];
            Random.Shared.NextBytes(bytes);

            Assert.Equal(AdminFilePutOutcome.Created, await Store.PutAsync(Request($"big/{size}.bin", bytes), default));
            Assert.Equal(bytes, await ReadAsync(AdminFilePath.Parse($"big/{size}.bin")));
        }
    }
}
