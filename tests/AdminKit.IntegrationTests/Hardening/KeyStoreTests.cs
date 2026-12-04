using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.IntegrationTests.Hardening;

/// <summary>The opt-in Data Protection key store in schema <c>admin</c>.</summary>
public sealed class KeyStoreTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Dictionary<string, string?> KeyStore = new()
    {
        ["PersistKeys"] = "false",
        ["AdminKit:StoreKeysInAdminSchema"] = "true",
    };

    [Fact]
    public async Task Elements_round_trip_through_the_table()
    {
        await using var host = await SignInHost.CreateAsync(postgres, extra: KeyStore);
        var repository = host.Factory.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository;
        Assert.IsType<AdminKitXmlRepository>(repository);

        repository.StoreElement(new XElement("key", new XAttribute("id", "k1"), new XElement("value", "a & <b>")), "key-k1");
        repository.StoreElement(new XElement("key", new XAttribute("id", "k2")), "key-k2");

        // The host can write its own key to the table at any time (id is a GUID, the value is
        // base64 that can contain any text), so only the elements of this test are checked.
        var elements = repository.GetAllElements().Where(e => (string?)e.Attribute("id") is "k1" or "k2").ToList();
        Assert.Equal(2, elements.Count);
        Assert.Equal("a & <b>", elements.Single(e => (string?)e.Attribute("id") == "k1").Element("value")!.Value);
        Assert.Equal("key-k2", await host.ScalarAsync<string>("SELECT friendly_name FROM admin.data_protection_keys WHERE xml LIKE '%id=\"k2\"%'"));
    }

    [Fact]
    public async Task The_key_ring_is_in_the_table_after_a_sign_in()
    {
        await using var host = await SignInHost.CreateAsync(postgres, extra: KeyStore);
        var adminId = await host.CreateAdminAsync();
        using var browser = await host.SignInAsync("owner@example.com", await host.EnableTotpAsync(adminId));

        Assert.True(await host.ScalarAsync<long>("SELECT count(*) FROM admin.data_protection_keys") >= 1);
    }

    [Fact]
    public async Task Two_hosts_on_one_database_share_the_admin_cookie()
    {
        await using var first = await SignInHost.CreateAsync(postgres, extra: KeyStore);
        await using var second = await SignInHost.CreateAsync(postgres, extra: KeyStore, database: first.Database);
        var adminId = await first.CreateAdminAsync();
        using var signedIn = await first.SignInAsync("owner@example.com", await first.EnableTotpAsync(adminId));

        using var other = second.NewBrowser();
        foreach (var (name, value) in signedIn.Cookies)
        {
            other.Cookies[name] = value;
        }

        using var page = await other.GetAsync("/admin/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task A_warning_on_start_when_the_keys_are_not_encrypted_at_rest()
    {
        await using var host = await SignInHost.CreateAsync(postgres, extra: KeyStore);

        Assert.Contains(host.Factory.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("without encryption at rest", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_warning_when_the_keys_are_protected_with_a_key_outside_the_database()
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=AdminKit test keys", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: KeyStore,
            services: s => s.AddDataProtection().ProtectKeysWithCertificate(certificate));

        Assert.DoesNotContain(host.Factory.Log.Entries, e => e.Message.Contains("without encryption at rest", StringComparison.Ordinal));
        Assert.NotNull(host.Factory.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor);
    }

    [Fact]
    public async Task The_option_and_a_host_key_repository_together_stop_the_start()
    {
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["PersistKeys"] = "true", ["AdminKit:StoreKeysInAdminSchema"] = "true" }));

        Assert.Contains("StoreDataProtectionKeysInAdminSchema", error.Message, StringComparison.Ordinal);
    }
}
