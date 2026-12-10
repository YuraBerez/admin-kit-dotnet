using AdminKit.Files.AzureBlob;
using AdminKit.Files.Tests;
using Azure.Core;

namespace AdminKit.Files.AzureBlob.Tests;

public sealed class AzureBlobOptionsTests
{
    private static AdminAzureBlobFilesOptions Valid() => new() { ConnectionString = "UseDevelopmentStorage=true", Container = "files" };

    [Fact]
    public void Valid_options_have_no_problem() => Assert.Empty(AzureBlobFileStore.Validate(Valid()));

    [Fact]
    public void A_container_name_follows_the_storage_rules()
    {
        foreach (var name in new[] { null, "", "ab", "UPPER", "a--b", "-ab", "ab-", "has_underscore", new string('a', 64) })
        {
            var options = Valid();
            options.Container = name;
            Assert.Contains(AzureBlobFileStore.Validate(options), e => e.Contains("Container", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Exactly_one_way_to_reach_the_container_is_needed()
    {
        var none = new AdminAzureBlobFilesOptions { Container = "files" };
        var two = Valid();
        two.ServiceUri = new Uri("https://example.blob.core.windows.net");
        two.Credential = new FakeCredential();

        Assert.Contains(AzureBlobFileStore.Validate(none), e => e.Contains("exactly one", StringComparison.Ordinal));
        Assert.Contains(AzureBlobFileStore.Validate(two), e => e.Contains("exactly one", StringComparison.Ordinal));
    }

    [Fact]
    public void A_service_uri_needs_https_and_a_credential()
    {
        var http = new AdminAzureBlobFilesOptions { Container = "files", ServiceUri = new Uri("http://example.blob.core.windows.net"), Credential = new FakeCredential() };
        var noCredential = new AdminAzureBlobFilesOptions { Container = "files", ServiceUri = new Uri("https://example.blob.core.windows.net") };
        var good = new AdminAzureBlobFilesOptions { Container = "files", ServiceUri = new Uri("https://example.blob.core.windows.net"), Credential = new FakeCredential() };

        Assert.NotEmpty(AzureBlobFileStore.Validate(http));
        Assert.NotEmpty(AzureBlobFileStore.Validate(noCredential));
        Assert.Empty(AzureBlobFileStore.Validate(good));
    }

    [Fact]
    public void A_service_uri_with_a_query_is_refused_with_a_clear_message()
    {
        var options = new AdminAzureBlobFilesOptions { Container = "files", ServiceUri = new Uri("https://example.blob.core.windows.net?sv=2024&sig=SECRET"), Credential = new FakeCredential() };

        var errors = AzureBlobFileStore.Validate(options).ToList();

        Assert.Contains(errors, e => e.Contains("query", StringComparison.Ordinal) && e.Contains("SAS", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public void The_key_prefix_and_the_limits_are_checked_and_no_message_holds_a_secret()
    {
        var options = Valid();
        options.ConnectionString = "AccountKey=SECRET-VALUE";
        options.KeyPrefix = "Bad Prefix/";
        options.MaxRetries = 99;
        options.NetworkTimeout = TimeSpan.Zero;

        var errors = AzureBlobFileStore.Validate(options).ToList();

        Assert.Equal(3, errors.Count);
        Assert.DoesNotContain(errors, e => e.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public void The_store_is_registered_once_with_a_validation()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        var builder = new AdminFilesBuilder(services);

        builder.UseAzureBlob(o => o.Container = "x");

        Assert.Contains(services, d => d.ServiceType == typeof(IAdminFileStore));
        Assert.Contains(services, d => d.ServiceType.Name == "FilesStoreRegistration");
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
