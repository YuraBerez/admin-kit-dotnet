using AdminKit.Files.S3;
using Amazon.S3;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Files.S3.Tests;

public sealed class S3OptionsTests
{
    private static AdminS3FilesOptions Valid() => new() { Bucket = "media" };

    [Fact]
    public void Minimal_options_are_valid() => Assert.Empty(S3FilesOptionsCheck.Validate(Valid()));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a/b")]
    public void A_bucket_is_required(string? bucket) =>
        Assert.Contains(S3FilesOptionsCheck.Validate(new AdminS3FilesOptions { Bucket = bucket }), e => e.StartsWith("Bucket", StringComparison.Ordinal));

    [Theory]
    [InlineData("Uploads")]
    [InlineData("a//b")]
    [InlineData("../x")]
    public void A_bad_prefix_is_refused(string prefix)
    {
        var options = Valid();
        options.KeyPrefix = prefix;

        Assert.Contains(S3FilesOptionsCheck.Validate(options), e => e.StartsWith("KeyPrefix", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("uploads", "uploads/")]
    [InlineData("site/media/", "site/media/")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void A_prefix_is_normalized(string? prefix, string expected)
    {
        Assert.True(S3FilesOptionsCheck.TryNormalizePrefix(prefix, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("https://acct.r2.cloudflarestorage.com", true)]
    [InlineData("http://localhost:9000", true)]
    [InlineData("http://10.0.0.5:9000", true)]
    [InlineData("http://minio:9000", true)]
    [InlineData("http://example.com", false)]
    [InlineData("https://user:pw@example.com", false)]
    [InlineData("https://example.com/?a=1", false)]
    [InlineData("ftp://example.com", false)]
    [InlineData("not a url", false)]
    public void The_service_url_is_checked(string url, bool valid)
    {
        var options = Valid();
        options.ServiceUrl = url;

        Assert.Equal(valid, !S3FilesOptionsCheck.Validate(options).Any());
    }

    [Fact]
    public void The_keys_must_come_as_a_pair()
    {
        var options = Valid();
        options.AccessKey = "key";

        Assert.Contains(S3FilesOptionsCheck.Validate(options), e => e.StartsWith("AccessKey", StringComparison.Ordinal));
        options.SecretKey = "secret";
        Assert.Empty(S3FilesOptionsCheck.Validate(options));
    }

    [Fact]
    public void The_timeout_and_the_retries_have_limits()
    {
        var options = Valid();
        options.Timeout = TimeSpan.Zero;
        options.MaxErrorRetry = 11;

        Assert.Equal(2, S3FilesOptionsCheck.Validate(options).Count());
    }

    [Fact]
    public void A_host_client_skips_the_connection_checks_but_not_the_bucket()
    {
        var options = new AdminS3FilesOptions { ClientFactory = _ => new AmazonS3Client("a", "b", Amazon.RegionEndpoint.USEast1), AccessKey = "only-one" };

        Assert.Equal(["Bucket is required and must be a bucket name, with no '/'."], S3FilesOptionsCheck.Validate(options));
    }

    [Fact]
    public void UseS3_registers_one_store_and_reports_all_problems()
    {
        var services = new ServiceCollection();
        var builder = (AdminFilesBuilder)Activator.CreateInstance(typeof(AdminFilesBuilder), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [services], null)!;

        builder.UseS3(o => o.Bucket = "media");

        var registration = services.BuildServiceProvider().GetServices<FilesStoreRegistration>().Single();
        Assert.Equal("S3", registration.Name);
        Assert.Empty(registration.Validate!());
    }
}
